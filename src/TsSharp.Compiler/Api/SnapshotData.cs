// Ported from TypeScript v7.1.2: tsc/internal/api/session.go (snapshotData, checkerSetup and what resolves handles)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using TsSharp.Api.Encoder;
using TsSharp.Ast;
using TsSharp.AstNav;
using TsSharp.Checking;
using TsSharp.Collections;
using TsSharp.Compiling;
using TsSharp.Core;
using TsSharp.Projects;
using TsSharp.Semver;
using TsSharp.TsPath;
using TsSharp.Vfs;
using Program = TsSharp.Compiling.Program;
using Type = TsSharp.Checking.Type;

namespace TsSharp.Api;

/// <summary>The symbols that the syntax tree of a file has, for references to them.</summary>
internal static class SourceFileSymbols
{
    private static readonly SourceFileDataKey<Dictionary<ulong, Symbol>> s_key = SourceFileDataKey<Dictionary<ulong, Symbol>>.NewSourceFileDataKey();

    public static Symbol? Get(SourceFile sourceFile, ulong id) => sourceFile.GetOrComputeData(s_key, Compute).GetValueOrDefault(id);

    private static Dictionary<ulong, Symbol> Compute(SourceFile file)
    {
        var index = new Dictionary<ulong, Symbol>(file.SymbolCount);
        var pending = new System.Collections.Generic.Stack<Symbol>();
        foreach (Node? node in EncoderUtil.GetNodeIndexTable(file).Nodes)
        {
            if (node is not null)
            {
                Add(node.Symbol());
                Add(node.LocalSymbol());
                AddAll(node.Locals());
            }
        }
        AddAll(file.GlobalExports);
        foreach (PatternAmbientModule module in file.PatternAmbientModules ?? [])
        {
            Add(module.Symbol);
        }
        return index;

        void Add(Symbol? symbol)
        {
            Push(symbol);
            while (pending.TryPop(out Symbol? next))
            {
                Push(next.Parent());
                Push(next.ExportSymbol());
                PushAll(next.Members());
                PushAll(next.Exports());
            }
        }

        void AddAll(SymbolTable? table)
        {
            foreach ((_, Symbol symbol) in table.All())
            {
                Add(symbol);
            }
        }

        void PushAll(SymbolTable? table)
        {
            foreach ((_, Symbol symbol) in table.All())
            {
                Push(symbol);
            }
        }

        void Push(Symbol? symbol)
        {
            if (symbol is not null && (symbol.Flags() & SymbolFlags.Transient) == 0 && index.TryAdd(AstUtil.GetSymbolId(symbol), symbol))
            {
                pending.Push(symbol);
            }
        }
    }
}

/// <summary>
/// A snapshot that a client has, with what the handles in the responses about it stand for. A client may have it more than
/// once: it goes away when all references are released.
/// </summary>
internal sealed class SnapshotData(ulong handle, Snapshot snapshot, IFS? fileSystem, OpenState openState)
{
    /// <summary>
    /// The IDs of symbols are the same in all projects, so they are registered for the whole snapshot: the same symbol asked
    /// of two projects has the same handle. With each is the project that it was first seen in, for lookups that need
    /// one and were given none.
    /// </summary>
    private readonly Dictionary<ulong, (Symbol symbol, Handle project)> symbols = [];

    /// <summary>The IDs of types and signatures are those of a checker, so each project has its own.</summary>
    private readonly Dictionary<Handle, ProjectRegistry> projects = [];
    private readonly Lock mu = new();

    private sealed class ProjectRegistry
    {
        public readonly Dictionary<uint, Type> Types = [];
        public readonly Dictionary<uint, Signature> Signatures = [];
    }

    public ulong Handle => handle;

    public Snapshot Snapshot => snapshot;

    /// <summary>What the client gave the snapshot instead of the one of the session.</summary>
    public IFS? FileSystem => fileSystem;

    public OpenState OpenState => openState;

    /// <summary>Guarded by the lock of the session's snapshots.</summary>
    public int RefCount = 1;

    public Program GetProgram(Handle projectHandle) => GetProject(projectHandle).GetProgram() ?? throw RequestException.Client("project has no program");

    public Project GetProject(Handle projectHandle) =>
        snapshot.ProjectCollection.GetProjectByHandle(projectHandle) ?? throw RequestException.Client($"project {projectHandle.Value} not found");

    /// <summary>
    /// Only symbols that the snapshot owns are registered; those of a file are found through it.
    /// </summary>
    public SymbolResponse? Symbol(Symbol? symbol, Handle canonicalProject)
    {
        if (symbol is null)
        {
            return null;
        }
        if (Responses.OwnerFile(symbol) is not null)
        {
            return Responses.FileSymbol(symbol);
        }
        if (canonicalProject.Value == 0)
        {
            throw new InvalidOperationException("registerSymbol requires a non-empty canonical project");
        }
        ulong id = AstUtil.GetSymbolId(symbol);
        lock (mu)
        {
            if (symbols.TryGetValue(id, out (Symbol symbol, Handle project) existing))
            {
                canonicalProject = existing.symbol == symbol ? existing.project : throw new InvalidOperationException("duplicate symbol");
            }
            else
            {
                symbols.Add(id, (symbol, canonicalProject));
            }
        }
        return Responses.Symbol(symbol, new SymbolReference { Id = id, Kind = SymbolOwnerKind.Snapshot, Snapshot = handle, Project = canonicalProject }, null);
    }

    public Symbol ResolveSymbol(ulong id)
    {
        if (id == 0)
        {
            throw RequestException.Client("empty symbol handle");
        }
        lock (mu)
        {
            return symbols.TryGetValue(id, out (Symbol symbol, Handle) entry) ? entry.symbol : throw RequestException.Client($"symbol handle {id} not found in snapshot registry");
        }
    }

    public TypeResponse? Type(Handle project, Type? t, Checker checker)
    {
        if (t is null)
        {
            return null;
        }
        RegisterType(project, t);
        TypeResponse response = Responses.Type(t);
        if ((t.Flags() & TypeFlags.Conditional) != 0)
        {
            response.ConditionalRootNode = Responses.Node(t.AsConditionalType().Root().Node());
        }
        response.Symbol = Responses.Reference(t.Symbol());
        response.AliasSymbol = t.Alias() is { } alias ? Responses.Reference(alias.Symbol()) : null;
        if ((t.ObjectFlags() & ObjectFlags.Mapped) != 0)
        {
            MappedType mapped = t.AsMappedType();
            mapped.ResolveComponents(checker, t);
            response.TypeParameter = RegisterType(project, mapped.TypeParameter());
            response.ConstraintType = RegisterType(project, mapped.ConstraintType());
            response.NameType = RegisterType(project, mapped.NameType());
            response.TemplateType = RegisterType(project, mapped.TemplateType());
        }
        if (CheckerUtil.IsTupleTypeTarget(t))
        {
            TupleElementInfo[] elements = t.AsTupleType().ElementInfos();
            for (int i = 0; i < elements.Length; i++)
            {
                if (elements[i].LabeledDeclaration() is { } declaration)
                {
                    if (response.LabeledElementDeclarations.Length == 0)
                    {
                        response.LabeledElementDeclarations = new NodeHandle[elements.Length];
                    }
                    response.LabeledElementDeclarations[i] = Responses.Node(declaration);
                }
            }
        }
        return response;
    }

    private uint RegisterType(Handle project, Type? t)
    {
        if (t is null)
        {
            return 0;
        }
        lock (mu)
        {
            Register(Registry(project).Types, t.Id(), t, "duplicate type");
        }
        return t.Id();
    }

    private ProjectRegistry Registry(Handle project)
    {
        if (project.Value == 0)
        {
            throw new InvalidOperationException("getOrCreateProjectRegistry: empty project ID");
        }
        if (!projects.TryGetValue(project, out ProjectRegistry? registry))
        {
            projects.Add(project, registry = new ProjectRegistry());
        }
        return registry;
    }

    private static void Register<T>(Dictionary<uint, T> registry, uint id, T value, string duplicate) where T : class
    {
        if (!registry.TryAdd(id, value) && registry[id] != value)
        {
            throw new InvalidOperationException(duplicate);
        }
    }

    public Type ResolveType(Handle project, uint id) => Resolve(project, id, "type", static registry => registry.Types);

    public Signature ResolveSignature(Handle project, ulong id) => Resolve(project, id, "signature", static registry => registry.Signatures);

    private T Resolve<T>(Handle project, ulong id, string kind, Func<ProjectRegistry, Dictionary<uint, T>> select) where T : class
    {
        if (id == 0)
        {
            throw RequestException.Client($"empty {kind} handle");
        }
        if (project.Value == 0)
        {
            throw RequestException.Client($"empty project ID for {kind} handle {id}");
        }
        lock (mu)
        {
            if (!projects.TryGetValue(project, out ProjectRegistry? registry))
            {
                throw RequestException.Client($"{kind} handle {id} not found (no registry for project {project.Value})");
            }
            return id <= uint.MaxValue && select(registry).TryGetValue((uint)id, out T? value) ? value : throw RequestException.Client($"{kind} handle {id} not found in project registry");
        }
    }

    public SignatureResponse? Signature(Handle project, Signature? signature)
    {
        if (signature is null)
        {
            return null;
        }
        lock (mu)
        {
            Register(Registry(project).Signatures, signature.Id(), signature, "duplicate signature");
        }
        return new SignatureResponse
        {
            Id = signature.Id(),
            Flags = (uint)signature.Flags(),
            Declaration = Responses.Node(signature.Declaration()),
            TypeParameters = Responses.TypeIDs(signature.TypeParameters()),
            Parameters = Array.ConvertAll(signature.Parameters() ?? [], static parameter => Responses.Reference(parameter)!.Value),
            ThisParameter = Responses.Reference(signature.ThisParameter()),
            Target = signature.Target()?.Id() ?? 0,
        };
    }

    /// <summary>
    /// The node of <c>index.#sourceFileID</c>, which is what clients make of the <c>index.kind.#sourceFileID.path</c> of a
    /// response.
    /// </summary>
    public static Node ResolveNode(Program program, string handle)
    {
        int dot = handle.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0)
        {
            throw InvalidNode(handle);
        }
        (uint index, Exception? err) = SemverUtil.ParseUint32(handle[..dot]);
        if (err is not null)
        {
            throw RequestException.Client($"invalid node handle {SemverUtil.GoQuote(handle)}", err);
        }
        ReadOnlySpan<char> fileKey = handle.AsSpan(dot + 1);
        if (fileKey is not ['#', .. ReadOnlySpan<char> fileID] || !ulong.TryParse(fileID, NumberStyles.None, CultureInfo.InvariantCulture, out ulong nodeID) || nodeID == 0)
        {
            throw InvalidNode(handle);
        }
        if (program.GetSourceFileByNodeID(nodeID) is { } sourceFile)
        {
            ReadOnlySpan<Node> nodes = EncoderUtil.GetNodeIndexTable(sourceFile).Nodes;
            if (index < (uint)nodes.Length && nodes[(int)index] is { } node)
            {
                return node;
            }
        }
        throw RequestException.Client($"node handle {SemverUtil.GoQuote(handle)} could not be resolved (file may not be loaded or handle may be stale)");

        static RequestException InvalidNode(string handle) => RequestException.Client($"invalid node handle {SemverUtil.GoQuote(handle)}");
    }
}

/// <summary>What a client opened.</summary>
internal sealed class OpenState
{
    public readonly HashSet<PathKey> Projects;
    public readonly HashSet<PathKey> Files;

    public OpenState() => (Projects, Files) = ([], []);

    public OpenState(OpenState other) => (Projects, Files) = ([.. other.Projects], [.. other.Files]);
}

/// <summary>
/// A program with its checker, for a request: the parameters of the request as the checker has them, and its answers as the
/// client gets them. Go: <c>checkerSetup</c>.
/// </summary>
internal sealed class CheckerSetup(SnapshotData sd, Program program, Checker checker, Handle project)
{
    public SnapshotData Data => sd;

    public Program Program => program;

    public Checker Checker => checker;

    public Handle ProjectHandle => project;

    public TypeResponse? Type(Type? type) => sd.Type(project, type, checker);

    /// <summary>With null for each that there is none for, and an empty list for no list.</summary>
    public TypeResponse?[] Types(ReadOnlySpan<Type> types)
    {
        var responses = new TypeResponse?[types.Length];
        for (int i = 0; i < responses.Length; i++)
        {
            responses[i] = Type(types[i]);
        }
        return responses;
    }

    public SymbolResponse? Symbol(Symbol? symbol) => sd.Symbol(symbol, project);

    public SymbolResponse?[] Symbols(ReadOnlySpan<Symbol> symbols)
    {
        var responses = new SymbolResponse?[symbols.Length];
        for (int i = 0; i < responses.Length; i++)
        {
            responses[i] = Symbol(symbols[i]);
        }
        return responses;
    }

    public SignatureResponse? Signature(Signature? signature) => sd.Signature(project, signature);

    public IndexInfoResponse? IndexInfo(IndexInfo? info) => info is null ? null : new IndexInfoResponse
    {
        KeyType = Type(info.KeyType())!,
        ValueType = Type(info.ValueType())!,
        IsReadonly = info.IsReadonly(),
        Declaration = Responses.Node(info.Declaration()),
    };

    public Type ResolveType(uint id) => sd.ResolveType(project, id);

    public Signature ResolveSignature(ulong id) => sd.ResolveSignature(project, id);

    public Symbol ResolveSymbol(SymbolReference reference)
    {
        switch (reference.Kind)
        {
            case SymbolOwnerKind.Snapshot:
                return reference.Snapshot == sd.Handle && reference.File is null
                    ? sd.ResolveSymbol(reference.Id)
                    : throw RequestException.Client("snapshot symbol reference does not match the requested checker");
            case SymbolOwnerKind.File:
                if (reference.File is null || reference.Snapshot != 0 || reference.Project.Value != 0)
                {
                    throw RequestException.Client("invalid file symbol reference");
                }
                if (program.GetSourceFileByPath(reference.File.Path) is not { } file || !file.IsDescribedBy(reference.File))
                {
                    throw RequestException.Client("source file is not part of the requested program");
                }
                return SourceFileSymbols.Get(file, reference.Id) ?? throw RequestException.Client($"symbol handle {reference.Id} not found in source file");
            default:
                throw RequestException.Client($"invalid symbol reference kind {(uint)reference.Kind}");
        }
    }

    public Node ResolveNode(string handle) => SnapshotData.ResolveNode(program, handle);

    /// <summary>The node of an optional handle, or the one at a position. Null if there is neither.</summary>
    public Node? ResolveLocation(string handle, DocumentIdentifier? file = null, uint? position = null)
    {
        if (handle != "")
        {
            return ResolveNode(handle);
        }
        return file is { } document && position is { } value ? AstNavUtil.GetTouchingPropertyName(ResolveFile(document, "source file not found: "), (int)value) : null;
    }

    public SourceFile ResolveFile(DocumentIdentifier file, string notFound) =>
        program.GetSourceFile(file.ToFileName(program.BaseDirectory())) ?? throw RequestException.Client(notFound + file);
}
