// Ported from TypeScript v7.1.2: tsc/internal/ls/callhierarchy.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Core;
using TsSharp.LanguageServices.LsConv;
using TsSharp.Lsp.LsProto;
using TsSharp.Printing;
using TsSharp.Scanning;
using TsSharp.SpanMapping;
using TsSharp.TsPath;
using static TsSharp.Ast.AstUtil;
using static TsSharp.AstNav.AstNavUtil;
using static TsSharp.LanguageServices.LanguageServiceUtil;
using Kind = TsSharp.Ast.Kind;
using Program = TsSharp.Compiling.Program;
using Range = TsSharp.Lsp.LsProto.Range;

namespace TsSharp.LanguageServices;

/// <param name="declaration">what contains the call, or (for outgoing calls) what is called</param>
internal readonly record struct callSite(Node declaration, TextRange textRange, SourceFile sourceFile);

public static partial class LanguageServiceUtil
{
    /// <summary>Indictates whether a node is named function or class expression.</summary>
    internal static bool isNamedExpression(Node node) =>
        (IsFunctionExpression(node) || IsClassExpression(node)) && node.Name() is { } name && IsIdentifier(name);

    internal static bool isVariableLike(Node node) => node != null && (IsPropertyDeclaration(node) || IsVariableDeclaration(node));

    /// <summary>Indicates whether a node is a function, arrow, or class expression assigned to a constant variable or class property.</summary>
    internal static bool isAssignedExpression(Node node)
    {
        if (!(IsFunctionExpression(node) || IsArrowFunction(node) || IsClassExpression(node)) || node.Name() != null)
        {
            return false;
        }
        var parent = node.Parent;
        return isVariableLike(parent) && parent.Initializer() == node && IsIdentifier(parent.Name()) &&
            ((GetCombinedNodeFlags(parent) & NodeFlags.Const) != 0 || IsPropertyDeclaration(parent));
    }

    /// <summary>
    /// Indicates whether a node could possibly be a call hierarchy declaration.
    ///
    /// See `resolveCallHierarchyDeclaration` for the specific rules.
    /// </summary>
    internal static bool isPossibleCallHierarchyDeclaration(Node node) => node?.Kind is
        Kind.SourceFile or
        Kind.ModuleDeclaration or
        Kind.FunctionDeclaration or
        Kind.FunctionExpression or
        Kind.ClassDeclaration or
        Kind.ClassExpression or
        Kind.ClassStaticBlockDeclaration or
        Kind.MethodDeclaration or
        Kind.MethodSignature or
        Kind.GetAccessor or
        Kind.SetAccessor;

    /// <summary>
    /// Indicates whether a node is a valid a call hierarchy declaration.
    ///
    /// See `resolveCallHierarchyDeclaration` for the specific rules.
    /// </summary>
    internal static bool isValidCallHierarchyDeclaration(Node node) => node?.Kind switch
    {
        Kind.SourceFile => true,
        Kind.ModuleDeclaration => IsIdentifier(node.Name()),
        Kind.FunctionDeclaration or
        Kind.ClassDeclaration or
        Kind.ClassStaticBlockDeclaration or
        Kind.MethodDeclaration or
        Kind.MethodSignature or
        Kind.GetAccessor or
        Kind.SetAccessor => true,
        Kind.FunctionExpression or Kind.ClassExpression or Kind.ArrowFunction => isNamedExpression(node) || isAssignedExpression(node),
        _ => false,
    };

    internal static Node getDefaultModifier(Node node) =>
        Array.Find(node.ModifierNodes() ?? [], static modifier => modifier.Kind == Kind.DefaultKeyword);

    /// <summary>Gets the node that can be used as a reference to a call hierarchy declaration.</summary>
    internal static Node getCallHierarchyDeclarationReferenceNode(Node node)
    {
        if (node == null)
        {
            return null;
        }

        if (IsSourceFile(node))
        {
            return node;
        }

        if (node.Name() is { } name)
        {
            return name;
        }

        return isAssignedExpression(node) ? node.Parent.Name() : getDefaultModifier(node);
    }

    /// <summary>Gets the symbol for a call hierarchy declaration.</summary>
    internal static Symbol getSymbolOfCallHierarchyDeclaration(Checker c, Node node)
    {
        if (IsClassStaticBlockDeclaration(node))
        {
            return null;
        }
        var location = getCallHierarchyDeclarationReferenceNode(node);
        return location == null ? null : c.GetSymbolAtLocation(location);
    }

    /// <summary>Gets the text and range for the name of a call hierarchy declaration.</summary>
    internal static (string text, TextRange range) getCallHierarchyItemName(Program program, Node node)
    {
        var sourceFile = GetSourceFileOfNode(node);
        if (IsSourceFile(node))
        {
            return (sourceFile.OriginalFileName().BaseName(), new TextRange(0, 0));
        }

        if ((IsFunctionDeclaration(node) || IsClassDeclaration(node)) && node.Name() == null && getDefaultModifier(node) is { } defaultModifier)
        {
            return ("default", new TextRange(ScannerUtil.SkipTrivia(sourceFile.Text(), defaultModifier.Pos()), defaultModifier.End()));
        }

        if (IsClassStaticBlockDeclaration(node))
        {
            var (c, done) = program.GetTypeCheckerForFile(Context.Background, sourceFile);
            try
            {
                var symbol = c.GetSymbolAtLocation(node.Parent);
                string prefix = symbol != null ? c.SymbolToString(symbol) + " " : "";
                return (prefix + "static {}", keywordRange("static".Length));
            }
            finally
            {
                done();
            }
        }

        var declName = isAssignedExpression(node) ? node.Parent.Name() : GetNameOfDeclaration(node);

        if (declName == null || !NodeIsPresent(declName))
        {
            if (IsFunctionDeclaration(node) || IsFunctionExpression(node))
            {
                return ("(anonymous)", keywordRange("function".Length));
            }
            if (IsClassDeclaration(node) || IsClassExpression(node))
            {
                return ("(anonymous)", keywordRange("class".Length));
            }
            Debug.Assert(declName != null, "Expected call hierarchy item to have a name");
        }

        string text = getTextOfCallHierarchyName(program, node, declName, node);
        return (text, new TextRange(ScannerUtil.SkipTrivia(sourceFile.Text(), declName.Pos()), declName.End()));

        TextRange keywordRange(int length)
        {
            int pos = ScannerUtil.SkipTrivia(sourceFile.Text(), moveRangePastModifiers(node).Pos);
            return new TextRange(pos, pos + length);
        }
    }

    internal static string getTextOfCallHierarchyName(Program program, Node sourceNode, Node name, Node printNode)
    {
        if (IsIdentifier(name) || IsStringOrNumericLiteralLike(name))
        {
            return name.Text();
        }
        if (IsComputedPropertyName(name) && IsStringOrNumericLiteralLike(name.Expression()))
        {
            return name.Expression().Text();
        }

        var sourceFile = GetSourceFileOfNode(sourceNode);
        var (c, done) = program.GetTypeCheckerForFile(Context.Background, sourceFile);
        try
        {
            if (c.GetSymbolAtLocation(name) is { } symbol && c.SymbolToString(symbol) is not "" and var text)
            {
                return text;
            }

            var (writer, putWriter) = PrinterUtil.GetSingleLineStringWriter();
            using (putWriter)
            {
                var printer = PrinterUtil.NewPrinter(new PrinterOptions { RemoveComments = true }, new PrintHandlers(), null);
                printer.Write(printNode, sourceFile, writer, null);
                return writer.String();
            }
        }
        finally
        {
            done();
        }
    }

    internal static string getCallHierarchyItemContainerName(Program program, Node node)
    {
        if (isAssignedExpression(node))
        {
            var parent = node.Parent;
            if (IsPropertyDeclaration(parent) && IsClassLike(parent.Parent))
            {
                var className = IsClassExpression(parent.Parent) ? GetAssignedName(parent.Parent) : parent.Parent.Name();
                if (className != null)
                {
                    return getTextOfCallHierarchyName(program, node, className, className);
                }
            }
            return parent.Parent.Parent?.Parent is { } block && IsModuleBlock(block) ? moduleName(block.Parent) : "";
        }

        switch (node.Kind)
        {
            case Kind.GetAccessor:
            case Kind.SetAccessor:
            case Kind.MethodDeclaration:
                if (node.Parent.Kind == Kind.ObjectLiteralExpression && GetAssignedName(node.Parent) is { } assignedName)
                {
                    return getTextOfCallHierarchyName(program, node, assignedName, assignedName);
                }
                if (GetNameOfDeclaration(node.Parent) is { } name)
                {
                    return getTextOfCallHierarchyName(program, node, name, name);
                }
                break;
            case Kind.FunctionDeclaration:
            case Kind.ClassDeclaration:
            case Kind.ModuleDeclaration:
                if (IsModuleBlock(node.Parent))
                {
                    return moduleName(node.Parent.Parent);
                }
                break;
        }

        return "";

        static string moduleName(Node node) => IsModuleDeclaration(node) && node.Name() is { } name && IsIdentifier(name) ? name.Text() : "";
    }

    internal static TextRange moveRangePastModifiers(Node node) =>
        new(node.ModifierNodes() is [.., var lastModifier] ? lastModifier.End() : node.Pos(), node.End());

    /// <summary>Finds the implementation of a function-like declaration, if one exists.</summary>
    internal static Node findImplementation(Checker c, Node node)
    {
        if (node == null || !IsFunctionLikeDeclaration(node) || node.Body() != null)
        {
            return node;
        }

        if (IsConstructorDeclaration(node))
        {
            return GetFirstConstructorWithBody(node.Parent);
        }

        if (IsFunctionDeclaration(node) || IsMethodDeclaration(node))
        {
            var valueDeclaration = getSymbolOfCallHierarchyDeclaration(c, node)?.ValueDeclaration();
            return valueDeclaration != null && IsFunctionLikeDeclaration(valueDeclaration) && valueDeclaration.Body() != null ? valueDeclaration : null;
        }

        return node;
    }

    /// <summary>Never null.</summary>
    internal static Node[] findAllInitialDeclarations(Checker c, Node node)
    {
        if (IsClassStaticBlockDeclaration(node) || getSymbolOfCallHierarchyDeclaration(c, node)?.Declarations() is not { } symbolDeclarations)
        {
            return [];
        }

        var sorted = new List<(RootedFilePath file, Node decl)>(symbolDeclarations.Length);
        foreach (var decl in symbolDeclarations)
        {
            sorted.Add((GetSourceFileOfNode(decl).FileName(), decl));
        }
        GoSort.SortFunc(sorted, static (a, b) => a.file != b.file ? a.file.Compare(b.file) : a.decl.Pos() - b.decl.Pos());

        var declarations = new List<Node>();
        Node lastDecl = null;
        foreach (var (_, decl) in sorted)
        {
            if (isValidCallHierarchyDeclaration(decl))
            {
                if (lastDecl == null || lastDecl.Parent != decl.Parent || lastDecl.End() != decl.Pos())
                {
                    declarations.Add(decl);
                }
                lastDecl = decl;
            }
        }
        return declarations.ToArray();
    }

    /// <summary>Find the implementation or the first declaration for a call hierarchy declaration.</summary>
    internal static Node[] findImplementationOrAllInitialDeclarations(Checker c, Node node)
    {
        if (IsClassStaticBlockDeclaration(node))
        {
            return [node];
        }

        if (IsFunctionLikeDeclaration(node) && findImplementation(c, node) is { } implementation)
        {
            return [implementation];
        }

        return findAllInitialDeclarations(c, node) is { Length: > 0 } declarations ? declarations : [node];
    }

    /// <summary>Resolves the call hierarchy declaration for a node. (Go returns a node, a list of nodes, or nil.)</summary>
    internal static Node[] resolveCallHierarchyDeclaration(Program program, Node location)
    {
        // A call hierarchy item must refer to either a SourceFile, Module Declaration, Class Static Block, or something intrinsically callable that has a name:
        // - Class Declarations
        // - Class Expressions (with a name)
        // - Function Declarations
        // - Function Expressions (with a name or assigned to a const variable)
        // - Arrow Functions (assigned to a const variable)
        // - Constructors
        // - Class `static {}` initializer blocks
        // - Methods
        // - Accessors
        //
        // If a call is contained in a non-named callable Node (function expression, arrow function, etc.), then
        // its containing `CallHierarchyItem` is a containing function or SourceFile that matches the above list.

        var (c, done) = program.GetTypeChecker(Context.Background);
        try
        {
            bool followingSymbol = false;

            while (location != null)
            {
                if (isValidCallHierarchyDeclaration(location))
                {
                    return findImplementationOrAllInitialDeclarations(c, location);
                }

                if (isPossibleCallHierarchyDeclaration(location) && FindAncestor(location, isValidCallHierarchyDeclaration) is { } ancestor)
                {
                    return findImplementationOrAllInitialDeclarations(c, ancestor);
                }

                if (IsDeclarationName(location))
                {
                    if (isValidCallHierarchyDeclaration(location.Parent))
                    {
                        return findImplementationOrAllInitialDeclarations(c, location.Parent);
                    }
                    if (isPossibleCallHierarchyDeclaration(location.Parent) && FindAncestor(location.Parent, isValidCallHierarchyDeclaration) is { } ancestorOfParent)
                    {
                        return findImplementationOrAllInitialDeclarations(c, ancestorOfParent);
                    }
                    if (isVariableLike(location.Parent) && location.Parent.Initializer() is { } parentInitializer && isAssignedExpression(parentInitializer))
                    {
                        return [parentInitializer];
                    }
                    return [];
                }

                if (IsConstructorDeclaration(location))
                {
                    return isValidCallHierarchyDeclaration(location.Parent) ? [location.Parent] : [];
                }

                if (location.Kind == Kind.StaticKeyword && IsClassStaticBlockDeclaration(location.Parent))
                {
                    location = location.Parent;
                    continue;
                }

                // #39453
                if (IsVariableDeclaration(location) && location.Initializer() is { } initializer && isAssignedExpression(initializer))
                {
                    return [initializer];
                }

                if (!followingSymbol && c.GetSymbolAtLocation(location) is { } symbol)
                {
                    if ((symbol.Flags() & SymbolFlags.Alias) != 0)
                    {
                        symbol = c.GetAliasedSymbol(symbol);
                    }
                    if (symbol.ValueDeclaration() is { } valueDeclaration)
                    {
                        followingSymbol = true;
                        location = valueDeclaration;
                        continue;
                    }
                }

                return [];
            }

            return [];
        }
        finally
        {
            done();
        }
    }

    internal static WorkspaceFolder? getContainingWorkspaceFolder(RootedDirectoryPath directory, WorkspaceFolder[] workspaceFolders, CaseSensitivity caseSensitivity)
    {
        var directoryPath = directory.AsPath();
        WorkspaceFolder? result = null;
        foreach (var folder in workspaceFolders)
        {
            var searchDirectory = directoryPath;
            // Like workspace.asRelativePath, resolve a workspace directory through its parent.
            if (caseSensitivity.ComparePaths(folder.Path.AsPath(), directoryPath) == 0)
            {
                searchDirectory = directoryPath.Directory().AsPath();
            }
            if (!caseSensitivity.ContainsPath(folder.Path, searchDirectory))
            {
                continue;
            }
            if (result is { } containingFolder &&
                (caseSensitivity.ComparePaths(containingFolder.Path.AsPath(), folder.Path.AsPath()) == 0 ||
                    !caseSensitivity.ContainsPath(containingFolder.Path, folder.Path.AsPath())))
            {
                continue;
            }
            result = folder;
        }
        return result;
    }

    internal static callSite? convertEntryToCallSite(ReferenceEntry entry)
    {
        if (entry.kind != entryKind.Node)
        {
            return null;
        }

        var node = entry.node;
        if (!IsCallOrNewExpressionTarget(node, true /*includeElementAccess*/, true /*skipPastOuterExpressions*/) &&
            !IsTaggedTemplateTag(node, true, true) &&
            !IsDecoratorTarget(node, true, true) &&
            !IsJsxOpeningLikeElementTagName(node, true, true) &&
            !IsRightSideOfPropertyAccess(node) &&
            !IsArgumentExpressionOfElementAccess(node))
        {
            return null;
        }

        var sourceFile = GetSourceFileOfNode(node);
        var declaration = FindAncestor(node, isValidCallHierarchyDeclaration) ?? sourceFile;
        return new callSite(declaration, new TextRange(ScannerUtil.SkipTrivia(sourceFile.Text(), node.Pos()), node.End()), sourceFile);
    }

    /// <summary>The call sites of each declaration, in the order of the first ones. (Go: a map, in random order.)</summary>
    internal static List<List<callSite>> groupByDeclaration(List<callSite> callSites)
    {
        var groups = new List<List<callSite>>();
        var groupOfDeclaration = new Dictionary<Node, List<callSite>>();
        foreach (var site in callSites)
        {
            if (!groupOfDeclaration.TryGetValue(site.declaration, out var group))
            {
                groupOfDeclaration.Add(site.declaration, group = []);
                groups.Add(group);
            }
            group.Add(site);
        }
        return groups;
    }

    internal static List<callSite> collectCallSites(Program program, Checker c, Node node)
    {
        var collector = new callSiteCollector(program);

        switch (node.Kind)
        {
            case Kind.SourceFile:
                collector.collect(node.Statements());
                break;

            case Kind.ModuleDeclaration:
                if (!HasSyntacticModifier(node, ModifierFlags.Ambient) && node.Body() is { } moduleBody && IsModuleBlock(moduleBody))
                {
                    collector.collect(moduleBody.Statements());
                }
                break;

            case Kind.FunctionDeclaration:
            case Kind.FunctionExpression:
            case Kind.ArrowFunction:
            case Kind.MethodDeclaration:
            case Kind.GetAccessor:
            case Kind.SetAccessor:
                if (findImplementation(c, node) is { } implementation)
                {
                    collector.collect(implementation.Parameters());
                    collector.collect(implementation.Body());
                }
                break;

            case Kind.ClassDeclaration:
            case Kind.ClassExpression:
                collector.collect(node.ModifierNodes());

                if (GetClassExtendsHeritageElement(node) is { } heritage)
                {
                    collector.collect(heritage.Expression());
                }

                foreach (var member in node.Members() ?? [])
                {
                    if (CanHaveModifiers(member))
                    {
                        collector.collect(member.ModifierNodes());
                    }

                    if (IsPropertyDeclaration(member))
                    {
                        collector.collect(member.Initializer());
                    }
                    else if (IsConstructorDeclaration(member))
                    {
                        if (member.Body() is { } body)
                        {
                            collector.collect(member.Parameters());
                            collector.collect(body);
                        }
                    }
                    else if (IsClassStaticBlockDeclaration(member))
                    {
                        collector.collect(member);
                    }
                }
                break;

            case Kind.ClassStaticBlockDeclaration:
                collector.collect(node.AsClassStaticBlockDeclaration().Body);
                break;

            default:
                Debug.AssertNever(node);
                break;
        }

        return collector.callSites;
    }

    private readonly struct callSiteCollector(Program program) : INodeVisitor
    {
        public readonly List<callSite> callSites = [];

        private void recordCallSite(Node node)
        {
            var target = node.Kind switch
            {
                Kind.TaggedTemplateExpression => node.AsTaggedTemplateExpression().Tag,
                Kind.JsxOpeningElement or Kind.JsxSelfClosingElement => node.TagName(),
                Kind.PropertyAccessExpression or Kind.ElementAccessExpression or Kind.ClassStaticBlockDeclaration => node,
                Kind.CallExpression or Kind.NewExpression or Kind.Decorator => node.Expression(),
                _ => null,
            };
            if (target == null)
            {
                return;
            }

            var declarations = resolveCallHierarchyDeclaration(program, target);
            if (declarations.Length == 0)
            {
                return;
            }

            var sourceFile = GetSourceFileOfNode(target);
            var textRange = new TextRange(ScannerUtil.SkipTrivia(sourceFile.Text(), target.Pos()), target.End());
            foreach (var declaration in declarations)
            {
                callSites.Add(new callSite(declaration, textRange, sourceFile));
            }
        }

        public void collect(Node[] nodes)
        {
            foreach (var node in nodes ?? [])
            {
                collect(node);
            }
        }

        public bool Visit(Node node)
        {
            collect(node);
            return false;
        }

        private void collectChildren(Node node)
        {
            var self = this;
            node.ForEachChild(ref self);
        }

        public void collect(Node node)
        {
            if (node == null)
            {
                return;
            }

            // do not descend into ambient nodes.
            if ((node.Flags & NodeFlags.Ambient) != 0)
            {
                return;
            }

            // do not descend into other call site declarations, other than class member names
            if (isValidCallHierarchyDeclaration(node))
            {
                if (IsClassLike(node))
                {
                    foreach (var member in node.Members() ?? [])
                    {
                        if (member.Name() is { } name && IsComputedPropertyName(name))
                        {
                            collect(name.Expression());
                        }
                    }
                }
                return;
            }

            switch (node.Kind)
            {
                case Kind.Identifier:
                case Kind.ImportEqualsDeclaration:
                case Kind.ImportDeclaration:
                case Kind.ExportDeclaration:
                case Kind.InterfaceDeclaration:
                case Kind.TypeAliasDeclaration:
                    // do not descend into nodes that cannot contain callable nodes
                    return;
                case Kind.TypeAssertionExpression:
                case Kind.AsExpression:
                case Kind.SatisfiesExpression:
                    // do not descend into the type side of an assertion
                    collect(node.Expression());
                    return;
                case Kind.VariableDeclaration:
                case Kind.Parameter:
                    // do not descend into the type of a variable or parameter declaration
                    collect(node.Name());
                    collect(node.Initializer());
                    return;
                case Kind.CallExpression:
                case Kind.NewExpression:
                    // do not descend into the type arguments of a call or new expression
                    recordCallSite(node);
                    collect(node.Expression());
                    collect(node.Arguments());
                    return;
                case Kind.TaggedTemplateExpression:
                    // do not descend into the type arguments of a tagged template expression
                    recordCallSite(node);
                    collect(node.AsTaggedTemplateExpression().Tag);
                    collect(node.AsTaggedTemplateExpression().Template);
                    return;
                case Kind.JsxOpeningElement:
                case Kind.JsxSelfClosingElement:
                    // do not descend into the type arguments of a JsxOpeningLikeElement
                    recordCallSite(node);
                    collect(node.TagName());
                    collect(node.Attributes());
                    return;
                case Kind.Decorator:
                    recordCallSite(node);
                    collect(node.Expression());
                    return;
                case Kind.PropertyAccessExpression:
                case Kind.ElementAccessExpression:
                    recordCallSite(node);
                    collectChildren(node);
                    return;
            }

            // do not descend into types
            if (!IsPartOfTypeNode(node))
            {
                collectChildren(node);
            }
        }
    }
}

public sealed partial class LanguageService
{
    /// <summary>Creates a `CallHierarchyItem` for a call hierarchy declaration.</summary>
    private CallHierarchyItem createCallHierarchyItem(Program program, Node node)
    {
        var sourceFile = GetSourceFileOfNode(node);
        var (nameText, nameRange) = getCallHierarchyItemName(program, node);
        string containerName;
        if (IsSourceFile(node))
        {
            var directory = sourceFile.OriginalFileName().Directory();
            containerName = directory.AsString();
            var workspaceFolders = host.GetWorkspaceFolders();
            if (getContainingWorkspaceFolder(directory, workspaceFolders, CaseSensitivity()) is { } containingFolder)
            {
                containerName = CaseSensitivity().RelativePathWithinDirectory(containingFolder.Path, directory.AsPath()).path.AsString();
                if (workspaceFolders.Length > 1 && containingFolder.Name != "")
                {
                    containerName = containingFolder.Name + "/" + containerName;
                }
            }
        }
        else
        {
            containerName = getCallHierarchyItemContainerName(program, node);
        }

        int fullStart = ScannerUtil.SkipTriviaEx(sourceFile.Text(), node.Pos(), new SkipTriviaOptions { StopAtComments = true });
        var (span, spanFidelity) = converters.ToLSPRangeForFeature(sourceFile, new TextRange(fullStart, node.End()), Feature.CallHierarchy);
        var (selectionSpan, selectionFidelity) = converters.ToLSPRangeForFeature(sourceFile, nameRange, Feature.CallHierarchy);
        if (!selectionFidelity.IsSingleSegment())
        {
            return null;
        }
        if (spanFidelity.IsNone() || sourceFile.ContentMapper() != "" && !lspRangeContains(span, selectionSpan))
        {
            span = selectionSpan;
        }

        return new CallHierarchyItem
        {
            Name = nameText,
            Kind = getSymbolKindFromNode(node),
            Uri = LsConvUtil.FileNameToDocumentURI(sourceFile.OriginalFileName()),
            Range = span,
            SelectionRange = selectionSpan,
            Detail = containerName != "" ? containerName : null,
        };

        // (Go: a function in definition.go.)
        static bool lspRangeContains(Range outer, Range inner) =>
            LsProtoUtil.ComparePositions(outer.Start, inner.Start) <= 0 && LsProtoUtil.ComparePositions(inner.End, outer.End) <= 0;
    }

    /// <summary>
    /// The declaration of a group of call sites, and the ranges of the calls. Go: what <c>convertCallSiteGroupToIncomingCall</c> and
    /// <c>convertCallSiteGroupToOutgoingCall</c> have in common.
    /// </summary>
    private (CallHierarchyItem item, Range[] fromRanges) convertCallSiteGroup(Program program, List<callSite> entries)
    {
        var fromRanges = new List<Range>(entries.Count);
        foreach (var entry in entries)
        {
            var (lspRange, fidelity) = converters.ToLSPRangeForFeature(entry.sourceFile, entry.textRange, Feature.CallHierarchy);
            if (!fidelity.IsNone())
            {
                fromRanges.Add(lspRange);
            }
        }
        var item = createCallHierarchyItem(program, entries[0].declaration);
        if (item == null || fromRanges.Count == 0)
        {
            return default;
        }

        GoSort.SortFunc(fromRanges, LsProtoUtil.CompareRanges);
        return (item, fromRanges.ToArray());
    }

    private static int compareCalls(CallHierarchyItem a, Range[] aRanges, CallHierarchyItem b, Range[] bRanges)
    {
        int uriComp = StringUtil.CompareCodePoints(a.Uri, b.Uri);
        return uriComp != 0 ? uriComp : aRanges.Length == 0 || bRanges.Length == 0 ? 0 : LsProtoUtil.CompareRanges(aRanges[0], bRanges[0]);
    }

    /// <summary>Gets the call sites that call into the provided call hierarchy declaration.</summary>
    private (CallHierarchyIncomingCallsOrNull result, Exception err) getIncomingCalls(Context ctx, Node declaration, CrossProjectOrchestrator orchestrator)
    {
        // Source files and modules have no incoming calls.
        if (IsSourceFile(declaration) || IsModuleDeclaration(declaration) || IsClassStaticBlockDeclaration(declaration))
        {
            return (default, null);
        }

        var location = getCallHierarchyDeclarationReferenceNode(declaration);
        if (location == null)
        {
            return (default, null);
        }
        var locationFile = GetSourceFileOfNode(location);
        int locationStart = ScannerUtil.GetTokenPosOfNode(location, locationFile, false /*includeJsDoc*/);
        if (converters.ToLSPPositionForFeature(locationFile, locationStart, Feature.CallHierarchy).fidelity.IsNone())
        {
            return (default, null);
        }

        // (Go: incomingEntry, which computes the two on demand.)
        var incomingEntry = new documentPosition(LsConvUtil.FileNameToDocumentURI(locationFile.OriginalFileName()), createLspPosition(locationStart, locationFile).position);

        var (result, err) = handleCrossProject(
            ctx,
            incomingEntry,
            orchestrator,
            static (ls, ctx, @params, data, options) => ls.symbolAndEntriesToIncomingCalls(data),
            combineIncomingCalls,
            false /*isRename*/,
            false /*implementations*/,
            default,
            null /*defaultProjectData*/);
        if (result.CallHierarchyIncomingCalls is { } calls)
        {
            GoSort.SortFunc(calls, static (a, b) => compareCalls(a.From, a.FromRanges, b.From, b.FromRanges));
        }
        return (result, err);
    }

    private (CallHierarchyIncomingCallsOrNull result, Exception err) symbolAndEntriesToIncomingCalls(SymbolAndEntriesData data)
    {
        var callSites = new List<callSite>();
        foreach (var symbolAndEntry in data.SymbolsAndEntries)
        {
            foreach (var entry in symbolAndEntry.references)
            {
                if (convertEntryToCallSite(entry) is { } site)
                {
                    callSites.Add(site);
                }
            }
        }

        if (callSites.Count == 0)
        {
            return (default, null);
        }

        var result = new List<CallHierarchyIncomingCall>();
        foreach (var sites in groupByDeclaration(callSites))
        {
            var (from, fromRanges) = convertCallSiteGroup(program, sites);
            if (from != null)
            {
                result.Add(new CallHierarchyIncomingCall { From = from, FromRanges = fromRanges });
            }
        }
        return (result.ToArray(), null);
    }

    /// <summary>Gets the call sites that call out of the provided call hierarchy declaration.</summary>
    private List<CallHierarchyOutgoingCall> getOutgoingCalls(Program program, Node declaration)
    {
        var result = new List<CallHierarchyOutgoingCall>();
        if ((declaration.Flags & NodeFlags.Ambient) != 0 || IsMethodSignatureDeclaration(declaration))
        {
            return result;
        }

        var (c, done) = program.GetTypeChecker(Context.Background);
        try
        {
            foreach (var sites in groupByDeclaration(collectCallSites(program, c, declaration)))
            {
                var (to, fromRanges) = convertCallSiteGroup(program, sites);
                if (to != null)
                {
                    result.Add(new CallHierarchyOutgoingCall { To = to, FromRanges = fromRanges });
                }
            }
        }
        finally
        {
            done();
        }

        GoSort.SortFunc(result, static (a, b) => compareCalls(a.To, a.FromRanges, b.To, b.FromRanges));
        return result;
    }

    public (CallHierarchyItemsOrNull result, Exception err) ProvidePrepareCallHierarchy(Context ctx, DocumentUri documentURI, Position position)
    {
        _ = ctx;
        var (program, file) = getProgramAndFile(documentURI);
        var items = new List<CallHierarchyItem>();
        var seen = new HashSet<Location>();
        foreach (var declaration in callHierarchyDeclarations(file, position, program, false))
        {
            if (createCallHierarchyItem(program, declaration) is { } item && seen.Add(new Location { Uri = item.Uri, Range = item.SelectionRange }))
            {
                items.Add(item);
            }
        }
        return (items.Count > 0 ? items.ToArray() : default(CallHierarchyItemsOrNull), null);
    }

    public (CallHierarchyIncomingCallsOrNull result, Exception err) ProvideCallHierarchyIncomingCalls(Context ctx, CallHierarchyItem item, CrossProjectOrchestrator orchestrator)
    {
        var file = program.GetSourceFile(item.Uri.FileName());
        if (file == null)
        {
            return (default, null);
        }

        var calls = new List<CallHierarchyIncomingCall>();
        var seen = new Dictionary<Location, CallHierarchyIncomingCall>();
        foreach (var declaration in callHierarchyDeclarations(file, item.SelectionRange.Start, program, true))
        {
            var (response, err) = getIncomingCalls(ctx, declaration, orchestrator);
            if (err != null)
            {
                return (default, err);
            }
            foreach (var call in response.CallHierarchyIncomingCalls ?? [])
            {
                var location = new Location { Uri = call.From.Uri, Range = call.From.SelectionRange };
                if (seen.TryGetValue(location, out var existing))
                {
                    existing.FromRanges = addMissingRanges(existing.FromRanges, call.FromRanges);
                }
                else
                {
                    seen.Add(location, call);
                    calls.Add(call);
                }
            }
        }
        return (calls.Count > 0 ? calls.ToArray() : default(CallHierarchyIncomingCallsOrNull), null);
    }

    public (CallHierarchyOutgoingCallsOrNull result, Exception err) ProvideCallHierarchyOutgoingCalls(Context ctx, CallHierarchyItem item)
    {
        _ = ctx;
        var file = program.GetSourceFile(item.Uri.FileName());
        if (file == null)
        {
            return (default, null);
        }

        var calls = new List<CallHierarchyOutgoingCall>();
        var seen = new Dictionary<Location, CallHierarchyOutgoingCall>();
        foreach (var declaration in callHierarchyDeclarations(file, item.SelectionRange.Start, program, true))
        {
            foreach (var call in getOutgoingCalls(program, declaration))
            {
                var location = new Location { Uri = call.To.Uri, Range = call.To.SelectionRange };
                if (seen.TryGetValue(location, out var existing))
                {
                    existing.FromRanges = addMissingRanges(existing.FromRanges, call.FromRanges);
                }
                else
                {
                    seen.Add(location, call);
                    calls.Add(call);
                }
            }
        }
        return (calls.Count > 0 ? calls.ToArray() : default(CallHierarchyOutgoingCallsOrNull), null);
    }

    private static Range[] addMissingRanges(Range[] ranges, Range[] added)
    {
        List<Range> result = [.. ranges];
        foreach (var range in added)
        {
            if (!result.Contains(range))
            {
                result.Add(range);
            }
        }
        return result.ToArray();
    }

    private List<Node> callHierarchyDeclarations(SourceFile file, Position position, Program program, bool allowSourceFile)
    {
        var declarations = new List<Node>();
        var seen = new HashSet<Node>();
        foreach (var mapped in converters.FromLSPPositionForSourceFile(file, position, Feature.CallHierarchy))
        {
            if (!mapped.Fidelity.IsSingleSegment())
            {
                continue;
            }
            var node = mapped.Position != 0 ? GetTouchingPropertyName(mapped.Script, mapped.Position) : mapped.Script;
            if (node == null || !allowSourceFile && node.Kind == Kind.SourceFile)
            {
                continue;
            }
            foreach (var declaration in resolveCallHierarchyDeclaration(program, node))
            {
                if (seen.Add(declaration))
                {
                    declarations.Add(declaration);
                }
            }
        }
        return declarations;
    }
}
