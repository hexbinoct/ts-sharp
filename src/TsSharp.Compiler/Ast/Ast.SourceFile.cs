// Ported from TypeScript v7.1.2: tsc/internal/ast/ast.go (PatternAmbientModule .. PragmaSpecification)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Threading;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.TsPath;
using SF = TsSharp.Ast.SubtreeFacts;
using MF = TsSharp.Ast.ModifierFlags;

namespace TsSharp.Ast;

// PatternAmbientModule

public sealed class PatternAmbientModule
{
    public Pattern Pattern;
    public Symbol Symbol;
}

public enum CommentDirectiveKind
{
    Unknown = 0,
    ExpectError = 1,
    Ignore = 2,
}

public struct CommentDirective
{
    public TextRange Loc;
    public CommentDirectiveKind Kind;
}

// SourceFile

public struct SourceFileMetaData
{
    public string PackageJsonType;
    public RootedDirectoryPath PackageJsonDirectory;
    public ModuleKind ImpliedNodeFormat; // Go: core.ResolutionMode (= ModuleKind)
}

/// <summary>
/// SourceFileDataKey identifies lazily-computed data attached to a SourceFile by another package. Prefer regular
/// SourceFile fields for ast-owned data.
/// </summary>
public sealed class SourceFileDataKey<T>
{
    internal readonly ulong key;

    private SourceFileDataKey(ulong key) => this.key = key;

    public static SourceFileDataKey<T> NewSourceFileDataKey() => new(sourceFileDataKeys.Next());
}

/// <summary>Not in the generic class: a static of that one exists for each type, and all keys share <c>SourceFile.data</c>.</summary>
internal static class sourceFileDataKeys
{
    private static ulong s_counter;

    internal static ulong Next() => Interlocked.Increment(ref s_counter);
}

internal sealed class sourceFileDataCell<T>
{
    internal T value;
    internal bool initialized;
    internal object syncLock;
}

public struct CheckJsDirective
{
    public bool Enabled;
    public CommentRange Range;
}

public interface HasFileName
{
    RootedFilePath FileName();
    PathKey PathKey();
}

public readonly record struct TokenCacheKey(Node parent, TextRange loc);

public enum MappedDiagnosticDirectivePolicy : byte
{
    Ignore = 0,
    Expect = 1,
}

public struct MappedDiagnosticDirective
{
    public TextRange OriginalRange;
    public TextRange VirtualRange;
    public MappedDiagnosticDirectivePolicy Policy;
    public int UnusedCode;
    public string UnusedMessageText;
    public string Source;
}

public struct ContentMapperSourceFileInfo
{
    public string ContentMapper;
    public string TransformIdentity;
    public SourceFileParseOptions ParseOptions;
    public RootedFilePath VirtualFileName;
    public string OriginalText;
    public TsSharp.SpanMapping.SpanMap SpanMap;
    public MappedDiagnosticDirective[] DiagnosticDirectives;
    public SourceFile[] SupplementalSourceFiles;
    public SourceFile CanonicalSourceFile;
}

public interface SourceFileLike
{
    string Text();
    int[] ECMALineMap(); // Go: []core.TextPos
}

/// <summary>Go: <c>type SourceFile struct</c> (hand-written; the generated partial adds the base members).</summary>
public sealed partial class SourceFile : HasFileName, SourceFileLike
{
    // Fields set by NewSourceFile
    internal RootedFilePath fileName; // For debugging convenience
    internal SourceFileParseOptions parseOptions;
    internal SourceText text; // Go: string
    internal ContentMapperSourceFileInfo? contentMapperInfo;
    public new NodeList Statements; // NodeList[*Statement]
    public Node EndOfFileToken; // TokenNode[*EndOfFileToken]

    // Fields for lazily-computed data owned by packages outside ast.
    private readonly Lock dataMu = new();
    private Dictionary<ulong, object> data;

    // Fields set by parser
    internal Diagnostic[] diagnostics;
    internal Diagnostic[] jsDiagnostics;
    internal Diagnostic[] jsdocDiagnostics;
    public LanguageVariant LanguageVariant;
    public ScriptKind ScriptKind;
    public bool IsDeclarationFile;
    public Tristate UsesUriStyleNodeCoreModules;
    public int IdentifierCount;
    internal Node[] imports; // []LiteralLikeNode
    public List<Node> ModuleAugmentations; // []ModuleName
    public List<string> AmbientModuleNames;
    public List<CommentDirective> CommentDirectives;
    internal Dictionary<Node, Node[]> jsdocCache;
    internal readonly ReaderWriterLockSlim jsdocMu = new(LockRecursionPolicy.NoRecursion);
    internal bool hasLazyJSDoc;
    private Set<string> identifiers;
    private bool identifiersInitialized;
    private object identifiersLock;
    public List<Node> ReparsedClones;
    public List<Pragma> Pragmas;
    public List<FileReference> ReferencedFiles;
    public List<FileReference> TypeReferenceDirectives;
    public List<FileReference> LibReferenceDirectives;
    public CheckJsDirective? CheckJsDirective;
    public int NodeCount;
    public int TextCount;
    public Node CommonJSModuleIndicator;
    // If this is the SourceFile itself, then this module was "forced"
    // to be an external module (previously "true").
    public Node ExternalModuleIndicator;

    // Fields set by binder

    private volatile bool isBound;
    private readonly Lock bindOnceLock = new();
    private bool bindOnceDone;
    internal Diagnostic[] bindDiagnostics;
    public int SymbolCount;
    public List<PatternAmbientModule> PatternAmbientModules;
    public SymbolTable GlobalExports;

    // Fields set by ECMALineMap

    private readonly Lock ecmaLineMapMu = new();
    private int[] ecmaLineMap;

    // Fields set by language service

    public UInt128 Hash; // Go: xxh3.Uint128
    private readonly Lock tokenCacheMu = new();
    private Dictionary<TokenCacheKey, Node> tokenCache;
    private NodeFactory tokenFactory;
    private readonly Lock declarationMapMu = new();
    private Dictionary<string, List<Node>> declarationMap;
    private Dictionary<string, int> nameTable;
    private bool nameTableInitialized;
    private object nameTableLock;

    // Fields for UTF-8 to UTF-16 position mapping

    private PositionMap positionMap;
    private bool positionMapInitialized;
    private object positionMapLock;

    public SourceFileParseOptions ParseOptions() => parseOptions;

    public new string Text() => text.Get();

    /// <summary>C#-only: keeps the text in half the memory until someone reads it again.</summary>
    internal void CompactText() => text.Compact();

    /// <summary>OriginalText returns the untransformed source text for content-mapped files, or Text() otherwise.</summary>
    public string OriginalText()
    {
        if (ContentMapper() != "")
        {
            return contentMapperInfo.Value.OriginalText;
        }
        return text.Get();
    }

    /// <summary>OriginalFileName returns the canonical filename associated with a supplemental source file, or FileName() otherwise.</summary>
    public RootedFilePath OriginalFileName()
    {
        var canonical = CanonicalSourceFile();
        if (canonical != null)
        {
            return canonical.FileName();
        }
        return FileName();
    }

    /// <summary>
    /// SpanMap returns the span map that maps positions in this file's transformed Text() back to its original,
    /// untransformed content, or null if the file is not content-mapped (or is a failure stub).
    /// </summary>
    public TsSharp.SpanMapping.SpanMap SpanMap()
    {
        if (contentMapperInfo == null)
        {
            return null;
        }
        return contentMapperInfo.Value.SpanMap;
    }

    /// <summary>IsContentMapped reports whether this file was produced by a content mapper.</summary>
    public bool IsContentMapped() => contentMapperInfo != null;

    /// <summary>ContentMapper returns the identity of the content mapper that produced this file, or "".</summary>
    public string ContentMapper()
    {
        if (contentMapperInfo == null)
        {
            return "";
        }
        return contentMapperInfo.Value.ContentMapper ?? "";
    }

    /// <summary>IsContentMapperFailureStub reports whether this file is the placeholder produced when a content mapper's transform failed.</summary>
    public bool IsContentMapperFailureStub() => ContentMapper() != "" && SpanMap() == null;

    public string ContentMapperTransformIdentity()
    {
        if (contentMapperInfo == null)
        {
            return "";
        }
        return contentMapperInfo.Value.TransformIdentity ?? "";
    }

    public RootedFilePath VirtualFileName()
    {
        if (contentMapperInfo == null)
        {
            return default;
        }
        return contentMapperInfo.Value.VirtualFileName;
    }

    /// <summary>ContentMapperParseOptions returns the parse options used to acquire this file from the mapped parse cache.</summary>
    public SourceFileParseOptions ContentMapperParseOptions()
    {
        if (contentMapperInfo == null)
        {
            return default;
        }
        return contentMapperInfo.Value.ParseOptions;
    }

    /// <summary>SetContentMapperInfo initializes all content-mapper metadata before the source file is published.</summary>
    public void SetContentMapperInfo(ContentMapperSourceFileInfo info)
    {
        if (contentMapperInfo != null)
        {
            throw new InvalidOperationException("content mapper source file info already set");
        }
        contentMapperInfo = info;
    }

    public MappedDiagnosticDirective[] DiagnosticDirectives()
    {
        if (contentMapperInfo == null)
        {
            return null;
        }
        return contentMapperInfo.Value.DiagnosticDirectives;
    }

    /// <summary>SupplementalSourceFiles returns the additional outputs produced from this canonical source file.</summary>
    public SourceFile[] SupplementalSourceFiles()
    {
        if (contentMapperInfo == null)
        {
            return null;
        }
        return contentMapperInfo.Value.SupplementalSourceFiles;
    }

    /// <summary>CanonicalSourceFile returns the canonical output associated with this supplemental source file.</summary>
    public SourceFile CanonicalSourceFile()
    {
        if (contentMapperInfo == null)
        {
            return null;
        }
        return contentMapperInfo.Value.CanonicalSourceFile;
    }

    /// <summary>IsContentMapperSupplemental reports whether this is an unnamed supplemental mapper output.</summary>
    public bool IsContentMapperSupplemental() => CanonicalSourceFile() != null;

    public T GetOrComputeData<T>(SourceFileDataKey<T> key, Func<SourceFile, T> compute)
    {
        var cell = getDataCell(key);
        return LazyInitializer.EnsureInitialized(ref cell.value, ref cell.initialized, ref cell.syncLock, () => compute(this));
    }

    /// <summary>The data of a key if it has been computed. (C#-only.)</summary>
    internal bool TryGetData<T>(SourceFileDataKey<T> key, out T value)
    {
        lock (dataMu)
        {
            var cell = data != null && data.TryGetValue(key.key, out var found) ? (sourceFileDataCell<T>)found : null;
            bool isComputed = cell != null && Volatile.Read(ref cell.initialized);
            value = isComputed ? cell.value : default;
            return isComputed;
        }
    }

    private sourceFileDataCell<T> getDataCell<T>(SourceFileDataKey<T> key)
    {
        if (key == null || key.key == 0)
        {
            throw new InvalidOperationException("invalid SourceFileDataKey; use NewSourceFileDataKey");
        }

        lock (dataMu)
        {
            data ??= [];
            if (data.TryGetValue(key.key, out var cell))
            {
                return (sourceFileDataCell<T>)cell;
            }
            var newCell = new sourceFileDataCell<T>();
            data[key.key] = newCell;
            return newCell;
        }
    }

    public bool HasIdentifier(string name)
    {
        LazyInitializer.EnsureInitialized(ref identifiers, ref identifiersInitialized, ref identifiersLock, () => collectIdentifiersForSourceFile(this));
        return identifiers.Has(name);
    }

    private static Set<string> collectIdentifiersForSourceFile(SourceFile sourceFile)
    {
        var identifiers = new Set<string>();
        // A delegate variable, as in Go: passing a local function to ForEachChild would allocate a Visitor per node.
        Visitor collect = null;
        collect = node =>
        {
            switch (node.Kind)
            {
                case Kind.Identifier:
                case Kind.PrivateIdentifier:
                case Kind.StringLiteral:
                case Kind.NumericLiteral:
                case Kind.BigIntLiteral:
                case Kind.NoSubstitutionTemplateLiteral:
                    identifiers.Add(node.Text());
                    break;
            }
            node.ForEachChild(collect);
            return false;
        };
        collect(sourceFile);
        return identifiers;
    }

    public RootedFilePath FileName() => parseOptions.FileName;

    public PathKey PathKey() => parseOptions.PathKey;

    public Node[] Imports() => imports;

    public Diagnostic[] Diagnostics() => diagnostics;

    public void SetDiagnostics(Diagnostic[] diags) => diagnostics = diags;

    public Diagnostic[] JSDiagnostics() => jsDiagnostics;

    public void SetJSDiagnostics(Diagnostic[] diags) => jsDiagnostics = diags;

    public Diagnostic[] JSDocDiagnostics() => jsdocDiagnostics;

    public void SetJSDocDiagnostics(Diagnostic[] diags) => jsdocDiagnostics = diags;

    public void SetJSDocCache(Dictionary<Node, Node[]> cache) => jsdocCache = cache;

    public void SetHasLazyJSDoc(bool lazy) => hasLazyJSDoc = lazy;

    internal Node[] jsdocCacheGet(Node n) => jsdocCache != null && jsdocCache.TryGetValue(n, out var jsdocs) ? jsdocs : null;

    internal Node[] resolveJSDoc(Node n)
    {
        if (AstUtil.parseJSDocForNode == null)
        {
            throw new InvalidOperationException("resolveJSDoc called but parseJSDocForNode is not registered; ensure the parser package is imported");
        }
        // Fast path: check cache under read lock
        jsdocMu.EnterReadLock();
        try
        {
            if (jsdocCache != null && jsdocCache.TryGetValue(n, out var cached))
            {
                return cached;
            }
        }
        finally
        {
            jsdocMu.ExitReadLock();
        }

        // Slow path: parse and cache under write lock
        jsdocMu.EnterWriteLock();
        try
        {
            // Double-check after acquiring write lock
            if (jsdocCache != null && jsdocCache.TryGetValue(n, out var cached))
            {
                return cached;
            }
            var jsdocs = AstUtil.parseJSDocForNode(this, n);
            jsdocCache ??= [];
            jsdocCache[n] = jsdocs;
            return jsdocs;
        }
        finally
        {
            jsdocMu.ExitWriteLock();
        }
    }

    public Diagnostic[] BindDiagnostics() => bindDiagnostics;

    public void SetBindDiagnostics(Diagnostic[] diags) => bindDiagnostics = diags;

    public new bool ForEachChild(Visitor v) => AstUtil.visitNodeList(v, Statements) || AstUtil.visit(v, EndOfFileToken);

    public new bool ForEachChild<TVisitor>(ref TVisitor v) where TVisitor : struct, INodeVisitor, allows ref struct =>
        AstUtil.visitNodeList(ref v, Statements) || AstUtil.visit(ref v, EndOfFileToken);

    public new Node VisitEachChild(NodeVisitor v) =>
        v.Factory.UpdateSourceFile(this, AstUtil.requiredChild(Statements, v.visitTopLevelStatements(Statements)), AstUtil.requiredChild(EndOfFileToken, v.visitToken(EndOfFileToken)));

    public bool IsJS() => AstUtil.IsSourceFileJS(this);

    internal void copyFrom(SourceFile other)
    {
        // Do not copy fields set by NewSourceFile (Text, FileName, Path, or Statements)
        if (other.contentMapperInfo != null)
        {
            SetContentMapperInfo(other.contentMapperInfo.Value);
        }
        LanguageVariant = other.LanguageVariant;
        ScriptKind = other.ScriptKind;
        IsDeclarationFile = other.IsDeclarationFile;
        UsesUriStyleNodeCoreModules = other.UsesUriStyleNodeCoreModules;
        imports = other.imports;
        ModuleAugmentations = other.ModuleAugmentations;
        AmbientModuleNames = other.AmbientModuleNames;
        CommentDirectives = other.CommentDirectives;
        Pragmas = other.Pragmas;
        ReferencedFiles = other.ReferencedFiles;
        TypeReferenceDirectives = other.TypeReferenceDirectives;
        LibReferenceDirectives = other.LibReferenceDirectives;
        CommonJSModuleIndicator = other.CommonJSModuleIndicator;
        ExternalModuleIndicator = other.ExternalModuleIndicator;
        Flags |= other.Flags;
    }

    public new Node Clone(NodeFactoryCoercible f)
    {
        var updated = f.AsNodeFactory().NewSourceFile(parseOptions, text, Statements, EndOfFileToken);
        var newFile = updated.AsSourceFile();
        newFile.copyFrom(this);
        return AstUtil.cloneNode(updated, this, f.AsNodeFactory().hooks);
    }

    internal override SF computeSubtreeFacts() => AstUtil.propagateNodeListSubtreeFacts(Statements, AstUtil.propagateSubtreeFacts);

    public int[] ECMALineMap()
    {
        var lineMap = Volatile.Read(ref ecmaLineMap);
        if (lineMap == null)
        {
            lock (ecmaLineMapMu)
            {
                lineMap = ecmaLineMap;
                if (lineMap == null)
                {
                    lineMap = CoreUtil.ComputeECMALineStarts(Text());
                    Volatile.Write(ref ecmaLineMap, lineMap);
                }
            }
        }
        return lineMap;
    }

    /// <summary>GetNameTable returns a map of all names in the file to their positions. If the name appears more than once, the value is -1.</summary>
    public Dictionary<string, int> GetNameTable()
    {
        return LazyInitializer.EnsureInitialized(ref nameTable, ref nameTableInitialized, ref nameTableLock, () =>
        {
            var table = new Dictionary<string, int>(IdentifierCount);

            bool Walk(Node node)
            {
                if (AstUtil.IsIdentifier(node) && !AstUtil.IsTagName(node) && node.Text() != "" ||
                    AstUtil.IsStringOrNumericLiteralLike(node) && AstUtil.literalIsName(node) ||
                    AstUtil.IsPrivateIdentifier(node))
                {
                    var t = node.Text();
                    if (table.ContainsKey(t))
                    {
                        table[t] = -1;
                    }
                    else
                    {
                        table[t] = node.Pos();
                    }
                }

                node.ForEachChild(Walk);
                var jsdocNodes = node.JSDoc(this);
                if (jsdocNodes != null)
                {
                    foreach (var jsdoc in jsdocNodes)
                    {
                        jsdoc.ForEachChild(Walk);
                    }
                }
                return false;
            }
            ForEachChild(Walk);
            return table;
        });
    }

    public bool IsBound() => isBound;

    /// <summary>GetPositionMap returns the PositionMap for this source file, computing it lazily.</summary>
    public PositionMap GetPositionMap() =>
        LazyInitializer.EnsureInitialized(ref positionMap, ref positionMapInitialized, ref positionMapLock, () => AstUtil.ComputePositionMap(Text()));

    public void BindOnce(Action bind)
    {
        // Go: sync.Once
        if (Volatile.Read(ref bindOnceDone))
        {
            return;
        }
        lock (bindOnceLock)
        {
            if (!bindOnceDone)
            {
                try
                {
                    bind();
                    isBound = true;
                }
                finally
                {
                    Volatile.Write(ref bindOnceDone, true);
                }
            }
        }
    }

    /// <summary>
    /// Gets a token from the file's token cache, or creates it if it does not already exist.
    /// This function should NOT be used for creating synthetic tokens that are not in the file in the first place.
    /// </summary>
    public Node GetOrCreateToken(Kind kind, int pos, int end, Node parent, TokenFlags flags)
    {
        lock (tokenCacheMu)
        {
            var loc = CoreUtil.NewTextRange(pos, end);
            var key = new TokenCacheKey(parent, loc);
            if (tokenCache != null && tokenCache.TryGetValue(key, out var cached))
            {
                if (cached.Kind != kind)
                {
                    throw new InvalidOperationException($"Token cache mismatch: {cached.Kind.String()} != {kind.String()}");
                }
                return cached;
            }
            if ((parent.Flags & NodeFlags.Reparsed) != 0)
            {
                throw new InvalidOperationException($"Cannot create token from reparsed node of kind {parent.Kind.String()}");
            }
            tokenCache ??= [];
            var token = createToken(kind, this, pos, end, flags);
            token.Loc = loc;
            token.Parent = parent;
            tokenCache[key] = token;
            return token;
        }
    }

    // `kind` should be a token kind.
    private static Node createToken(Kind kind, SourceFile file, int pos, int end, TokenFlags flags)
    {
        file.tokenFactory ??= AstUtil.NewNodeFactory(default);
        var text = file.Text()[pos..end];
        switch (kind)
        {
            case Kind.NumericLiteral:
                return file.tokenFactory.NewNumericLiteral(text, flags);
            case Kind.BigIntLiteral:
                return file.tokenFactory.NewBigIntLiteral(text, flags);
            case Kind.StringLiteral:
                return file.tokenFactory.NewStringLiteral(text, flags);
            case Kind.JsxText:
            case Kind.JsxTextAllWhiteSpaces:
                return file.tokenFactory.NewJsxText(text, kind == Kind.JsxTextAllWhiteSpaces);
            case Kind.RegularExpressionLiteral:
                return file.tokenFactory.NewRegularExpressionLiteral(text, flags);
            case Kind.NoSubstitutionTemplateLiteral:
                return file.tokenFactory.NewNoSubstitutionTemplateLiteral(text, flags);
            case Kind.TemplateHead:
                return file.tokenFactory.NewTemplateHead(text, "" /*rawText*/, flags);
            case Kind.TemplateMiddle:
                return file.tokenFactory.NewTemplateMiddle(text, "" /*rawText*/, flags);
            case Kind.TemplateTail:
                return file.tokenFactory.NewTemplateTail(text, "" /*rawText*/, flags);
            case Kind.Identifier:
                return file.tokenFactory.NewIdentifier(text);
            case Kind.PrivateIdentifier:
                return file.tokenFactory.NewPrivateIdentifier(text);
            default: // Punctuation and keywords
                return file.tokenFactory.NewToken(kind);
        }
    }

    public Dictionary<string, List<Node>> GetDeclarationMap()
    {
        lock (declarationMapMu)
        {
            declarationMap ??= computeDeclarationMap();
            return declarationMap;
        }
    }

    private Dictionary<string, List<Node>> computeDeclarationMap()
    {
        var result = new Dictionary<string, List<Node>>();

        void AddDeclaration(Node declaration)
        {
            var name = AstUtil.GetDeclarationName(declaration);
            if (name != "")
            {
                if (!result.TryGetValue(name, out var list))
                {
                    result[name] = list = [];
                }
                list.Add(declaration);
            }
        }

        bool Visit(Node node)
        {
            switch (node.Kind)
            {
                case Kind.FunctionDeclaration:
                case Kind.FunctionExpression:
                case Kind.MethodDeclaration:
                case Kind.MethodSignature:
                {
                    var declarationName = AstUtil.GetDeclarationName(node);
                    if (declarationName != "")
                    {
                        result.TryGetValue(declarationName, out var declarations);
                        Node lastDeclaration = null;
                        if (declarations != null && declarations.Count != 0)
                        {
                            lastDeclaration = declarations[^1];
                        }
                        // Check whether this declaration belongs to an "overload group".
                        if (lastDeclaration != null && node.Parent == lastDeclaration.Parent && node.Symbol() == lastDeclaration.Symbol())
                        {
                            // Overwrite the last declaration if it was an overload and this one is an implementation.
                            if (node.Body() != null && lastDeclaration.Body() == null)
                            {
                                declarations[^1] = node;
                            }
                        }
                        else
                        {
                            if (declarations == null)
                            {
                                result[declarationName] = declarations = [];
                            }
                            declarations.Add(node);
                        }
                    }
                    node.ForEachChild(Visit);
                    break;
                }
                case Kind.ClassDeclaration:
                case Kind.ClassExpression:
                case Kind.InterfaceDeclaration:
                case Kind.TypeAliasDeclaration:
                case Kind.EnumDeclaration:
                case Kind.ModuleDeclaration:
                case Kind.ImportEqualsDeclaration:
                case Kind.ImportClause:
                case Kind.NamespaceImport:
                case Kind.GetAccessor:
                case Kind.SetAccessor:
                case Kind.TypeLiteral:
                    AddDeclaration(node);
                    node.ForEachChild(Visit);
                    break;
                case Kind.ImportSpecifier:
                case Kind.ExportSpecifier:
                    if (node.PropertyName() != null)
                    {
                        AddDeclaration(node);
                    }
                    break;
                case Kind.Parameter:
                    // Only consider parameter properties
                    if (!AstUtil.HasSyntacticModifier(node, MF.ParameterPropertyModifier))
                    {
                        break;
                    }
                    goto case Kind.VariableDeclaration;
                case Kind.VariableDeclaration:
                case Kind.BindingElement:
                {
                    var name = node.Name();
                    if (name != null)
                    {
                        if (AstUtil.IsBindingPattern(name))
                        {
                            node.Name().ForEachChild(Visit);
                        }
                        else
                        {
                            if (node.Initializer() != null)
                            {
                                Visit(node.Initializer());
                            }
                            AddDeclaration(node);
                        }
                    }
                    break;
                }
                case Kind.EnumMember:
                case Kind.PropertyDeclaration:
                case Kind.PropertySignature:
                    AddDeclaration(node);
                    break;
                case Kind.ExportDeclaration:
                {
                    // Handle named exports case e.g.:
                    //    export {a, b as B} from "mod";
                    var exportClause = node.AsExportDeclaration().ExportClause;
                    if (exportClause != null)
                    {
                        if (AstUtil.IsNamedExports(exportClause))
                        {
                            foreach (var element in exportClause.Elements())
                            {
                                Visit(element);
                            }
                        }
                        else
                        {
                            Visit(exportClause.AsNamespaceExport().Name());
                        }
                    }
                    break;
                }
                case Kind.ImportDeclaration:
                {
                    var importClause = node.AsImportDeclaration().ImportClause;
                    if (importClause != null)
                    {
                        // Handle default import case e.g.:
                        //    import d from "mod";
                        if (importClause.Name() != null)
                        {
                            AddDeclaration(importClause.Name());
                        }
                        // Handle named bindings in imports e.g.:
                        //    import * as NS from "mod";
                        //    import {a, b as B} from "mod";
                        var namedBindings = importClause.AsImportClause().NamedBindings;
                        if (namedBindings != null)
                        {
                            if (namedBindings.Kind == Kind.NamespaceImport)
                            {
                                AddDeclaration(namedBindings);
                            }
                            else
                            {
                                foreach (var element in namedBindings.Elements())
                                {
                                    Visit(element);
                                }
                            }
                        }
                    }
                    break;
                }
                case Kind.BinaryExpression:
                    switch (AstUtil.GetAssignmentDeclarationKind(node))
                    {
                        case JSDeclarationKind.ExportsProperty:
                        case JSDeclarationKind.ThisProperty:
                        case JSDeclarationKind.Property:
                            AddDeclaration(node);
                            break;
                    }
                    node.ForEachChild(Visit);
                    break;
                default:
                    node.ForEachChild(Visit);
                    break;
            }
            return false;
        }
        ForEachChild(Visit);
        return result;
    }
}

public sealed partial class NodeFactory
{
    public Node NewSourceFile(SourceFileParseOptions opts, string text, NodeList statements, Node endOfFileToken) =>
        NewSourceFile(opts, new SourceText(text), statements, endOfFileToken);

    internal Node NewSourceFile(SourceFileParseOptions opts, SourceText text, NodeList statements, Node endOfFileToken)
    {
        var data = new SourceFile();
        data.fileName = opts.FileName;
        data.parseOptions = opts;
        data.text = text;
        data.Statements = statements;
        data.EndOfFileToken = endOfFileToken;
        return newNode(Kind.SourceFile, data);
    }

    public Node UpdateSourceFile(SourceFile node, NodeList statements, Node endOfFileToken)
    {
        if (statements != node.Statements || endOfFileToken != node.EndOfFileToken)
        {
            var updated = NewSourceFile(node.parseOptions, node.text, statements, endOfFileToken).AsSourceFile();
            updated.copyFrom(node);
            return AstUtil.updateNode(updated, node, hooks);
        }
        return node;
    }

    public CommentRange NewCommentRange(Kind kind, int pos, int end, bool hasTrailingNewLine) => new()
    {
        TextRange = CoreUtil.NewTextRange(pos, end),
        Kind = kind,
        HasTrailingNewLine = hasTrailingNewLine,
    };
}

public static partial class AstUtil
{
    public static string GetDeclarationName(Node declaration)
    {
        var name = GetNonAssignedNameOfDeclaration(declaration);
        if (name != null)
        {
            if (IsComputedPropertyName(name))
            {
                if (IsStringOrNumericLiteralLike(name.Expression()))
                {
                    return name.Expression().Text();
                }
                if (IsPropertyAccessExpression(name.Expression()))
                {
                    return name.Expression().Name().Text();
                }
            }
            else if (IsPropertyName(name))
            {
                return name.Text();
            }
        }
        return "";
    }
}

/// <summary>Go: <c>type CommentRange struct { core.TextRange; Kind; HasTrailingNewLine }</c></summary>
public struct CommentRange
{
    public TextRange TextRange;
    public Kind Kind;
    public bool HasTrailingNewLine;

    public readonly int Pos() => TextRange.Pos;

    public readonly int End() => TextRange.End;
}

public struct FileReference
{
    public TextRange TextRange;
    public string FileName;
    public ModuleKind ResolutionMode; // Go: core.ResolutionMode
    public bool Preserve;

    public readonly int Pos() => TextRange.Pos;

    public readonly int End() => TextRange.End;
}

public struct PragmaArgument
{
    public TextRange TextRange;
    public string Name;
    public string Value;

    public readonly int Pos() => TextRange.Pos;

    public readonly int End() => TextRange.End;
}

public struct Pragma
{
    public CommentRange CommentRange;
    public string Name;
    public Dictionary<string, PragmaArgument> Args;
}

/// <summary>Go: <c>type PragmaKindFlags = uint8</c></summary>
[Flags]
public enum PragmaKindFlags : byte
{
    TripleSlashXML = 1 << 0,
    SingleLine = 1 << 1,
    MultiLine = 1 << 2,
    None = 0,
    All = TripleSlashXML | SingleLine | MultiLine,
    Default = All,
}

public struct PragmaArgumentSpecification
{
    public string Name;
    public bool Optional;
    public bool CaptureSpan;
}

public sealed class PragmaSpecification
{
    public PragmaArgumentSpecification[] Args;
    public PragmaKindFlags Kind;

    public bool IsTripleSlash() => (Kind & PragmaKindFlags.TripleSlashXML) > 0;
}
