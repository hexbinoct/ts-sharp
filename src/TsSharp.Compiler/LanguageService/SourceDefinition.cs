// Ported from TypeScript v7.1.2: tsc/internal/ls/sourcedefinition.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Binding;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.Lsp.LsProto;
using TsSharp.Module;
using TsSharp.ModuleSpecifiers;
using TsSharp.PackageJsonParsing;
using TsSharp.Parsing;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using TsSharp.Vfs;
using static TsSharp.Ast.AstUtil;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Kind = TsSharp.Ast.Kind;
using Program = TsSharp.Compiling.Program;

namespace TsSharp.LanguageServices;

public sealed partial class LanguageService
{
    public (DefinitionResponse, Exception) ProvideSourceDefinition(Context ctx, DocumentUri documentURI, Position position)
    {
        var (program, file) = getProgramAndFile(documentURI);
        var positions = converters.FromLSPPositionForSourceFile(file, position, Feature.Definition);
        bool clientSupportsLink = LsProtoUtil.GetClientCapabilities(ctx).TextDocument.Definition.LinkSupport;
        var results = new List<DefinitionResponse>(positions.Length);
        foreach (var mapped in positions)
        {
            if (mapped.Fidelity.IsSingleSegment())
            {
                results.Add(provideSourceDefinitionAtPosition(ctx, program, mapped.Script, mapped.Position, clientSupportsLink));
            }
        }
        return (combineDefinitionResponses(results, clientSupportsLink), null);
    }

    private DefinitionResponse provideSourceDefinitionAtPosition(Context ctx, Program program, SourceFile file, int pos, bool clientSupportsLink)
    {
        var resolver = new sourceDefResolver(this, program, file.FileName());
        var node = AstNavUtil.GetTouchingPropertyName(file, pos);

        if (node.Kind == Kind.SourceFile)
        {
            // Triple-slash directives are comments, not AST nodes, so
            // GetTouchingPropertyName returns the SourceFile node.
            var (tripleSlashDeclarations, @ref) = resolver.resolveTripleSlashReference(file, pos, program);
            if (tripleSlashDeclarations.Length != 0)
            {
                var (refRange, _) = createLspRangeFromBounds(@ref.Pos(), @ref.End(), file);
                return createDefinitionLocations(refRange, clientSupportsLink, tripleSlashDeclarations, null /*reference*/, Feature.Definition);
            }
            return default;
        }

        var (originSelectionRange, _) = createLspRangeFromNode(node, file);

        var containingModuleSpecifier = findContainingModuleSpecifier(node);
        if (containingModuleSpecifier != null && IsSourcePhaseImport(containingModuleSpecifier.Parent))
        {
            return provideDefinitionAtPosition(ctx, program, file, pos, clientSupportsLink);
        }

        // If the cursor is directly on a module specifier string, resolve to the
        // implementation file's entry point.
        if (node == containingModuleSpecifier)
        {
            var specifierMode = program.GetModeForUsageLocation(file, containingModuleSpecifier);
            var implementationFile = resolver.resolveImplementation(containingModuleSpecifier.Text(), specifierMode);
            if (!implementationFile.IsEmpty && resolver.getOrParseSourceFile(implementationFile) is { } sourceFile)
            {
                return createDefinitionLocations(originSelectionRange, clientSupportsLink, getSourceDefinitionEntryDeclarations(sourceFile), null, Feature.Definition);
            }
            return provideDefinitionAtPosition(ctx, program, file, pos, clientSupportsLink);
        }

        // Phase 1: Syntactic fast path — when the cursor is inside an
        // import/require/export, forward-resolve the module specifier to an
        // implementation file and search it directly. This avoids acquiring
        // the type checker entirely when the fast path succeeds.
        RootedFilePath resolvedImplFile = default;
        if (containingModuleSpecifier != null)
        {
            var specifierMode = program.GetModeForUsageLocation(file, containingModuleSpecifier);
            resolvedImplFile = resolver.resolveImplementation(containingModuleSpecifier.Text(), specifierMode);
        }

        if (!resolvedImplFile.IsEmpty)
        {
            var names = getCandidateSourceDeclarationNames(node, null);
            var moduleResults = resolver.searchImplementationFile(node, resolvedImplFile, names);
            if (moduleResults.Length != 0)
            {
                if (!IsPartOfTypeNode(node) && !IsPartOfTypeOnlyImportOrExportDeclaration(node) || hasConcreteSourceDeclarations(moduleResults))
                {
                    return createDefinitionLocations(originSelectionRange, clientSupportsLink, uniqueDeclarationNodes(moduleResults), null, Feature.Definition);
                }
            }
        }

        // Phase 2: Type checker path — acquire the checker for the original file
        // and use its declarations and module specifier to map to source
        // implementations. This is the only point where the checker is used;
        // after this, only the NoDts module resolver and file parsing are needed.
        var (checkerDeclarations, moduleSpecifier) = getSourceDefCheckerInfo(ctx, program, file, node);

        // Phase 3: Map checker results to source definitions.
        var declarations = resolver.resolveFromCheckerInfo(node, resolvedImplFile, checkerDeclarations, moduleSpecifier);
        if (declarations.Length == 0)
        {
            // If we resolved an implementation file from an import/export but
            // couldn't find specific declarations, fall back to the file entry
            // point rather than the standard definition provider — unless the
            // checker found declarations that are all type-only (e.g. interfaces),
            // in which case the .d.ts definition is more appropriate.
            if (containingModuleSpecifier != null && !resolvedImplFile.IsEmpty && !hasConcreteSourceDeclarations(checkerDeclarations)
                && resolver.getOrParseSourceFile(resolvedImplFile) is { } sourceFile)
            {
                return createDefinitionLocations(originSelectionRange, clientSupportsLink, getSourceDefinitionEntryDeclarations(sourceFile), null, Feature.Definition);
            }
            return provideDefinitionAtPosition(ctx, program, file, pos, clientSupportsLink);
        }
        return createDefinitionLocations(originSelectionRange, clientSupportsLink, declarations, null /*reference*/, Feature.Definition);
    }
}

/// <summary>
/// sourceDefResolver resolves source definitions by mapping .d.ts declarations
/// to their implementation files (.js/.ts). It uses the NoDts module resolver
/// and file parsing for resolution, but never acquires the type checker or
/// the original program; all checker-dependent work is done before results
/// are passed in. Where Go returns nil, it returns an empty array.
/// </summary>
internal sealed class sourceDefResolver
{
    private readonly LanguageService ls;
    private readonly IFS fs;
    private readonly CompilerOptions options;
    private readonly RootedFilePath resolveFrom;
    private readonly DefaultResolver resolver;
    private readonly Dictionary<RootedFilePath, SourceFile> parsedFiles = [];

    private sealed class sourceDefResolutionHost(IFS fs, RootedDirectoryPath currentDirectory) : IResolutionHost
    {
        public IFS FS() => fs;

        public RootedDirectoryPath GetCurrentDirectory() => currentDirectory;
    }

    /// <summary>Go: <c>(*LanguageService).newSourceDefResolver</c>.</summary>
    internal sourceDefResolver(LanguageService ls, Program program, RootedFilePath resolveFrom)
    {
        this.ls = ls;
        this.resolveFrom = resolveFrom;
        fs = program.Host().FS();
        options = program.Options();
        var noDtsOptions = options.Clone();
        noDtsOptions.NoDtsResolution = Tristate.TSTrue;
        resolver = ModuleUtil.NewResolver(new ResolverOptions
        {
            Host = new sourceDefResolutionHost(fs, program.BaseDirectory()),
            CompilerOptions = noDtsOptions,
            TypingsLocation = program.GetGlobalTypingsCacheLocation(),
            ContentMappers = new ContentMapperResolution
            {
                Extensions = program.CommandLine().ContentMapperExtensions(),
                FileMatcher = program.CommandLine().ContentMapperFileMatcher(),
            },
        });
    }

    /// <summary>
    /// resolveFromCheckerInfo maps type-checker declarations to source
    /// implementations. It uses only the NoDts module resolver and file parsing;
    /// the type checker and original request file are not needed.
    /// </summary>
    internal Node[] resolveFromCheckerInfo(Node node, RootedFilePath resolvedImplFile, Node[] checkerDeclarations, string moduleSpecifier)
    {
        // If we don't yet have a forward-resolved implementation file, try to
        // recover a module specifier from the checker (e.g. from the import that
        // brought the symbol into scope, or from the root of an access expression).
        if (resolvedImplFile.IsEmpty && moduleSpecifier != "")
        {
            resolvedImplFile = resolveImplementation(moduleSpecifier, inferImpliedNodeFormat(resolveFrom));
        }

        // For property access where the checker found no declarations (e.g.
        // mapped types), search the implementation file for the property name.
        if (checkerDeclarations.Length == 0 && !resolvedImplFile.IsEmpty)
        {
            var names = getCandidateSourceDeclarationNames(node, null);
            var results = searchImplementationFile(node, resolvedImplFile, names);
            if (results.Length != 0)
            {
                return uniqueDeclarationNodes(results);
            }
        }

        var mapped = new List<Node>();
        foreach (var declaration in checkerDeclarations)
        {
            mapped.AddRange(mapDeclarationToSource(node, declaration, resolvedImplFile));
        }
        var declarations = uniqueDeclarationNodes(CoreUtil.AsSpan(mapped));
        return hasConcreteSourceDeclarations(declarations) ? declarations : [];
    }

    /// <summary>
    /// resolveTripleSlashReference handles /// &lt;reference path/types="..."/&gt; directives.
    /// For path references to .js files, it returns the entry declarations directly.
    /// For path references to .d.ts files or type references, it uses the NoDts
    /// resolver to find the corresponding implementation file.
    /// </summary>
    internal (Node[] declarations, FileReference @ref) resolveTripleSlashReference(SourceFile file, int pos, Program program)
    {
        if (getReferenceAtPosition(file, pos, program) is not { file: { } referenced, reference: var reference })
        {
            return ([], default);
        }

        // If the referenced file is already an implementation file, return it directly.
        if (!referenced.IsDeclarationFile)
        {
            return (getSourceDefinitionEntryDeclarations(referenced), reference.GetValueOrDefault());
        }

        // The referenced file is a .d.ts. Try to find the implementation file
        // using the NoDts module resolver via findImplementationFileFromDtsFileName.
        var dtsFileName = referenced.FileName();
        var preferredMode = inferImpliedNodeFormat(dtsFileName);
        var implementationFile = findImplementationFileFromDtsFileName(dtsFileName, preferredMode);
        if (implementationFile.IsEmpty || getOrParseSourceFile(implementationFile) is not { } sourceFile)
        {
            return ([], default);
        }
        return (getSourceDefinitionEntryDeclarations(sourceFile), reference.GetValueOrDefault());
    }

    /// <summary>
    /// searchImplementationFile searches an implementation file for declarations
    /// matching the given names. Returns nothing when no declarations matched; callers
    /// fall through to the checker path or to the standard definition provider.
    /// </summary>
    internal Node[] searchImplementationFile(Node originalNode, RootedFilePath implementationFile, List<string> names)
    {
        if (implementationFile.IsEmpty || getOrParseSourceFile(implementationFile) is not { } sourceFile)
        {
            return [];
        }
        if (isDefaultImportName(originalNode))
        {
            // For default imports, only search for "default" declarations to avoid
            // matching unrelated declarations with the same identifier name.
            var defaultDeclarations = findDeclarationsInFile(implementationFile, ["default"], []);
            return defaultDeclarations.Length != 0
                ? filterPreferredSourceDeclarations(originalNode, defaultDeclarations)
                : getSourceDefinitionEntryDeclarations(sourceFile);
        }
        return filterPreferredSourceDeclarations(originalNode, findDeclarationsInFile(implementationFile, names, []));
    }

    private Node[] mapDeclarationToSource(Node originalNode, Node declaration, RootedFilePath resolvedImplFile)
    {
        var (file, startPos) = getFileAndStartPosFromDeclaration(declaration);
        var fileName = file.FileName();

        if (ls.tryGetSourcePosition(fileName, startPos) is { } mapped && getOrParseSourceFile(mapped.FileName) is { } sourceFile)
        {
            return [findClosestDeclarationNode(sourceFile, mapped.Pos)];
        }

        if (!fileName.IsDeclarationFile())
        {
            return [declaration];
        }

        var implementationFile = resolvedImplFile;
        if (implementationFile.IsEmpty)
        {
            // Reverse-resolve .d.ts path to implementation file. This path is only
            // reached for declarations with no associated module specifier (e.g.
            // globals, ambient declarations, or when forward resolution failed).
            var dtsFileName = GetSourceFileOfNode(declaration).FileName();
            var preferredMode = inferImpliedNodeFormat(dtsFileName);
            implementationFile = findImplementationFileFromDtsFileName(dtsFileName, preferredMode);
        }

        return searchImplementationFile(originalNode, implementationFile, getCandidateSourceDeclarationNames(originalNode, declaration));
    }

    private RootedFilePath findImplementationFileFromDtsFileName(RootedFilePath dtsFileName, ModuleKind preferredMode)
    {
        string jsExt = ModuleUtil.TryGetJSExtensionForFileName(dtsFileName, options);
        if (jsExt != "")
        {
            var candidate = dtsFileName.ChangeExtension(jsExt);
            if (fs.FileExists(candidate))
            {
                return candidate;
            }
        }

        var parts = ModuleSpecifiersUtil.GetNodeModulePathParts(dtsFileName);
        if (parts == null || parts.HasNestedNodeModules || parts.IsDirectNodeModulesFile)
        {
            return default;
        }

        string packageName = ModuleUtil.GetPackageNameFromTypesPackageName(ModuleUtil.UnmangleScopedPackageName(parts.PackageName));
        if (packageName == "")
        {
            return default;
        }

        // Try resolving as a package subpath first (e.g. "pkg/dist/utils"), then
        // fall back to the bare package name (e.g. "pkg"). This covers both main
        // entrypoints and deep imports without needing to inspect package.json
        // entrypoints.
        if (!parts.PackageRelativePath.IsEmpty)
        {
            var specifier = TsPathUtil.ToModuleSpecifier(packageName).ResolveRelative(parts.PackageRelativePath).RemoveFileExtension();
            var implementationFile = resolveImplementation(specifier.AsString(), preferredMode);
            if (!implementationFile.IsEmpty)
            {
                return implementationFile;
            }
        }
        return resolveImplementation(packageName, preferredMode);
    }

    internal RootedFilePath resolveImplementation(string moduleName, ModuleKind preferredMode) =>
        resolveImplementationFrom(moduleName, resolveFrom, preferredMode);

    private RootedFilePath resolveImplementationFrom(string moduleName, RootedFilePath resolveFromFile, ModuleKind preferredMode)
    {
        for (int i = 0; i < 3; i++)
        {
            var mode = i switch
            {
                0 => preferredMode,
                1 => ModuleKind.ESNext,
                _ => ModuleKind.CommonJS,
            };
            if (i != 0 && mode == preferredMode)
            {
                continue;
            }
            var (resolved, _, _) = resolver.ResolveModuleName(moduleName, resolveFromFile, mode, null);
            if (resolved.IsResolved() && !resolved.ResolvedFileName.IsDeclarationFile())
            {
                return resolved.ResolvedFileName;
            }
        }
        return default;
    }

    internal SourceFile getOrParseSourceFile(RootedFilePath fileName)
    {
        var program = ls.GetProgram();
        if (program.GetSourceFile(fileName) is { } programFile)
        {
            return programFile;
        }
        if (parsedFiles.TryGetValue(fileName, out var sourceFile))
        {
            return sourceFile;
        }
        if (ls.ReadFile(fileName) is (var text, true))
        {
            sourceFile = ParserUtil.ParseSourceFile(
                new SourceFileParseOptions { FileName = fileName, PathKey = program.PathKeyForFileName(fileName) },
                text,
                // A declaration map's `sources` entries are arbitrary strings, so the
                // file name here may not have a recognized extension.
                CoreUtil.EnsureScriptKindFromFileName(fileName));
            BinderUtil.BindSourceFile(sourceFile);
        }
        parsedFiles.Add(fileName, sourceFile);
        return sourceFile;
    }

    /// <summary>
    /// inferImpliedNodeFormat determines the module format for a source file that may not be
    /// in the program, using the file extension and nearest package.json "type" field.
    /// </summary>
    private ModuleKind inferImpliedNodeFormat(RootedFilePath fileName)
    {
        string packageJsonType = "";
        var scope = resolver.GetPackageScopeForPath(fileName.Directory());
        if (scope.Exists() && scope.Contents.Type.GetValue() is (var value, true))
        {
            packageJsonType = value;
        }
        return GetImpliedNodeFormatForFile(fileName, packageJsonType);
    }

    private Node[] findDeclarationsInFile(RootedFilePath fileName, List<string> names, HashSet<RootedFilePath> seen)
    {
        if (fileName.IsEmpty || names.Count == 0 || !seen.Add(fileName) || getOrParseSourceFile(fileName) is not { } sourceFile)
        {
            return [];
        }

        var declarations = findDeclarationNodesByName(sourceFile, names);
        if (hasConcreteSourceDeclarations(declarations))
        {
            return declarations;
        }

        var forwarded = new List<Node>();
        foreach (var forwardedFile in getForwardedImplementationFiles(sourceFile))
        {
            forwarded.AddRange(findDeclarationsInFile(forwardedFile, names, seen));
        }
        if (forwarded.Count != 0)
        {
            return hasConcreteSourceDeclarations(CoreUtil.AsSpan(forwarded))
                ? uniqueDeclarationNodes(CoreUtil.AsSpan(forwarded))
                : uniqueDeclarationNodes([.. declarations, .. forwarded]);
        }
        return declarations;
    }

    private List<RootedFilePath> getForwardedImplementationFiles(SourceFile sourceFile)
    {
        var preferredMode = inferImpliedNodeFormat(sourceFile.FileName());

        var files = new List<RootedFilePath>();
        foreach (var imp in sourceFile.Imports() ?? [])
        {
            var implementationFile = resolveImplementationFrom(imp.Text(), sourceFile.FileName(), preferredMode);
            if (!implementationFile.IsEmpty && !files.Contains(implementationFile))
            {
                files.Add(implementationFile);
            }
        }
        return files;
    }
}

public static partial class LanguageServiceUtil
{
    /// <summary>
    /// getSourceDefCheckerInfo acquires the type checker for the given file and
    /// returns the definition declarations for node along with the module specifier
    /// of the import that brought the symbol into scope (empty if not applicable).
    /// </summary>
    internal static (Node[] declarations, string moduleSpecifier) getSourceDefCheckerInfo(Context ctx, Program program, SourceFile file, Node node)
    {
        var (c, done) = program.GetTypeCheckerForFile(ctx, file);
        try
        {
            var declarations = getDeclarationsFromLocation(c, node);
            bool isPropertyName = node.Parent != null && IsAccessExpression(node.Parent) && node.Parent.Name() == node;
            if (declarations.Length == 0 && isPropertyName && node.Parent.Expression() is { } left)
            {
                declarations = c.GetPropertyOfType(c.GetTypeAtLocation(left), node.Text())?.Declarations() ?? [];
            }
            if (tryGetSignatureDeclaration(c, node) is { } calledDeclaration)
            {
                declarations = [.. CoreUtil.Filter(declarations, static node => !IsFunctionLike(node)) ?? [], calledDeclaration];
            }

            // Extract module specifier from the import that brought this symbol into
            // scope. For property access (obj.prop), walk up the access chain to the
            // root expression's symbol.
            var resolveNode = node;
            if (isPropertyName)
            {
                var expr = node.Parent.Expression();
                while (expr != null && IsAccessExpression(expr))
                {
                    expr = expr.Expression();
                }
                resolveNode = expr ?? node;
            }
            foreach (var d in c.GetSymbolAtLocation(resolveNode)?.Declarations() ?? [])
            {
                if (!IsImportSpecifier(d) && !IsImportClause(d) && !IsNamespaceImport(d) && !IsImportEqualsDeclaration(d))
                {
                    continue;
                }
                if (CheckerUtil.TryGetModuleSpecifierFromDeclaration(d) is { } spec)
                {
                    return (declarations, spec.Text());
                }
            }

            return (declarations, "");
        }
        finally
        {
            done();
        }
    }

    internal static bool isDefaultImportName(Node node) =>
        node?.Parent != null && IsImportClause(node.Parent) && node.Parent.Name() == node && node.Parent.Parent != null
        && IsDefaultImport(node.Parent.Parent);

    internal static Node getSourceDefinitionEntryNode(SourceFile sourceFile) =>
        sourceFile.Statements.Nodes is [var first, ..] ? first : sourceFile;

    internal static Node[] getSourceDefinitionEntryDeclarations(SourceFile sourceFile) => [getSourceDefinitionEntryNode(sourceFile)];

    internal static Node findContainingModuleSpecifier(Node node)
    {
        for (var current = node; current != null; current = current.Parent)
        {
            if (IsAnyImportOrReExport(current) || IsRequireCall(current, true /*requireStringLiteralLikeArgument*/) || IsImportCall(current))
            {
                if (GetExternalModuleName(current) is { } moduleSpecifier && IsStringLiteralLike(moduleSpecifier))
                {
                    return moduleSpecifier;
                }
            }
        }
        return null;
    }

    internal static List<string> getCandidateSourceDeclarationNames(Node originalNode, Node declaration)
    {
        var names = new List<string>();
        if (declaration != null)
        {
            if (GetNameOfDeclaration(declaration) is { } name)
            {
                string text = GetTextOfPropertyName(name);
                if (text != "")
                {
                    names.Add(text);
                }
            }
            if (declaration.Kind == Kind.ExportAssignment)
            {
                names.Add("default");
            }
            if (isDefaultExportedFunctionOrClass(declaration))
            {
                names.Add("default");
            }
            if ((IsImportSpecifier(declaration) || IsExportSpecifier(declaration)) && declaration.PropertyName() is { } propName)
            {
                names.Add(propName.Text());
            }
        }
        if (originalNode != null)
        {
            if (IsIdentifier(originalNode) || IsPrivateIdentifier(originalNode))
            {
                names.Add(originalNode.Text());
            }
            if (isDefaultImportName(originalNode))
            {
                names.Add("default");
            }
            if (originalNode.Parent is { } parent && (IsImportSpecifier(parent) || IsExportSpecifier(parent)) && parent.PropertyName() is { } propName)
            {
                names.Add(propName.Text());
            }
        }
        return names;
    }

    internal static bool isDefaultExportedFunctionOrClass(Node node) =>
        (IsFunctionDeclaration(node) || IsClassDeclaration(node)) && (node.ModifierFlags() & ModifierFlags.ExportDefault) == ModifierFlags.ExportDefault;

    internal static Node[] findDeclarationNodesByName(SourceFile sourceFile, List<string> names)
    {
        var wanted = new HashSet<string>(names);
        wanted.Remove("");
        if (wanted.Count == 0)
        {
            return [];
        }

        bool wantDefault = wanted.Remove("default");
        var visitor = new declarationNodesByNameVisitor(wanted, wantDefault);
        sourceFile.ForEachChild(ref visitor);
        return uniqueDeclarationNodes(CoreUtil.AsSpan(visitor.declarations));
    }

    private struct declarationNodesByNameVisitor(HashSet<string> wanted, bool wantDefault) : INodeVisitor
    {
        /// <summary>Only keep declarations at the shallowest depth, like getTopMostDeclarationNamesInFile.</summary>
        public readonly List<Node> declarations = [];

        private int minDepth = int.MaxValue;

        public bool Visit(Node node)
        {
            bool matched = GetNameOfDeclaration(node) is { } name && GetTextOfPropertyName(name) is not "" and var text && wanted.Contains(text)
                || wantDefault && (node.Kind == Kind.ExportAssignment || isDefaultExportedFunctionOrClass(node));
            if (matched)
            {
                int depth = getContainerDepth(node);
                if (depth < minDepth)
                {
                    minDepth = depth;
                    declarations.Clear();
                }
                if (depth == minDepth)
                {
                    declarations.Add(node);
                }
            }
            return node.ForEachChild(ref this);
        }
    }

    /// <summary>
    /// getContainerDepth counts the number of container nodes above a declaration,
    /// matching the behavior of getDepth in getTopMostDeclarationNamesInFile.
    /// </summary>
    internal static int getContainerDepth(Node node)
    {
        int depth = 0;
        for (var current = node; current != null; current = getContainerNode(current))
        {
            depth++;
        }
        return depth;
    }

    internal static Node[] filterPreferredSourceDeclarations(Node originalNode, Node[] declarations)
    {
        if (declarations.Length <= 1 || originalNode == null)
        {
            return declarations;
        }
        if (getPropertyLikeSourceDeclarations(originalNode, declarations) is { Length: > 0 } propertyLike)
        {
            return propertyLike;
        }
        if (CoreUtil.Filter(declarations, isConcreteSourceDeclaration) is { Length: > 0 } concrete)
        {
            return concrete;
        }
        return declarations;
    }

    internal static Node[] getPropertyLikeSourceDeclarations(Node originalNode, Node[] declarations)
    {
        if (originalNode.Parent == null || !IsAccessExpression(originalNode.Parent) || originalNode.Parent.Name() != originalNode)
        {
            return null;
        }
        return CoreUtil.Filter(declarations, static node => node.Kind is
            Kind.PropertyAssignment or
            Kind.ShorthandPropertyAssignment or
            Kind.PropertyDeclaration or
            Kind.PropertySignature or
            Kind.MethodDeclaration or
            Kind.MethodSignature or
            Kind.GetAccessor or
            Kind.SetAccessor or
            Kind.EnumMember);
    }

    internal static bool hasConcreteSourceDeclarations(ReadOnlySpan<Node> declarations) => CoreUtil.Some(declarations, isConcreteSourceDeclaration);

    internal static bool isConcreteSourceDeclaration(Node node)
    {
        if (!IsDeclaration(node) || node.Kind == Kind.ExportAssignment)
        {
            return false;
        }
        if ((IsBinaryExpression(node) || IsCallExpression(node)) && GetAssignmentDeclarationKind(node) != JSDeclarationKind.None)
        {
            return false;
        }
        return node.Kind is not (
            Kind.Parameter or
            Kind.TypeParameter or
            Kind.BindingElement or
            Kind.ImportClause or
            Kind.ImportSpecifier or
            Kind.NamespaceImport or
            Kind.ExportSpecifier or
            Kind.PropertyAccessExpression or
            Kind.ElementAccessExpression);
    }

    internal static Node[] uniqueDeclarationNodes(ReadOnlySpan<Node> nodes)
    {
        var seen = new HashSet<(RootedFilePath fileName, TextRange loc)>();
        var result = new List<Node>(nodes.Length);
        foreach (var node in nodes)
        {
            if (node != null && seen.Add((GetSourceFileOfNode(node).FileName(), node.Loc)))
            {
                result.Add(node);
            }
        }
        return result.ToArray();
    }

    internal static Node findClosestDeclarationNode(SourceFile sourceFile, int pos)
    {
        for (var current = AstNavUtil.GetTouchingPropertyName(sourceFile, pos); current != null; current = current.Parent)
        {
            if (IsDeclaration(current) || current.Kind == Kind.ExportAssignment)
            {
                return current;
            }
        }
        return getSourceDefinitionEntryNode(sourceFile);
    }
}
