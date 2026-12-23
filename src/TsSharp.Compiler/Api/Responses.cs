// Ported from TypeScript v7.1.2: tsc/internal/api/proto.go (what makes the responses)
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using TsSharp.Api.Encoder;
using TsSharp.Ast;
using TsSharp.Checking;
using TsSharp.Collections;
using TsSharp.Core;
using TsSharp.DiagnosticWriter;
using TsSharp.JsNum;
using TsSharp.Localization;
using TsSharp.Projects;
using TsSharp.Scanning;
using TsSharp.Semver;
using TsSharp.TsOptions;
using Type = TsSharp.Checking.Type;

namespace TsSharp.Api;

/// <summary>What a request asks a program or its checker for.</summary>
internal interface IProjectParams
{
    ulong Snapshot { get; }

    Handle Project { get; }
}

/// <summary>Whether a symbol belongs to its source file or to the snapshot that made it.</summary>
public enum SymbolOwnerKind : uint
{
    File = 0,
    Snapshot = 1,
}

/// <summary>What the compiler has, as the messages have it.</summary>
internal static class Responses
{
    private static readonly SourceFileDataKey<SourceFileDescriptor> s_descriptorKey = SourceFileDataKey<SourceFileDescriptor>.NewSourceFileDataKey();

    /// <summary>
    /// The number of a syntax tree, which another one of the same text does not have: it is what a reference from the
    /// client is checked with.
    /// </summary>
    public static ulong SourceFileNodeID(SourceFile sourceFile) => AstUtil.GetNodeId(sourceFile);

    public static SourceFileDescriptor Descriptor(SourceFile sourceFile) => sourceFile.GetOrComputeData(s_descriptorKey, static file =>
    {
        SourceFileParseOptions options = file.ParseOptions();
        int parseOptionsKey = (options.ExternalModuleIndicatorOptions.JSX ? 1 : 0) | (options.ExternalModuleIndicatorOptions.Force ? 2 : 0);
        return new SourceFileDescriptor
        {
            FileName = options.FileName,
            Path = options.PathKey,
            ContentHash = EncoderUtil.SourceFileHash(file),
            ParseOptionsKey = parseOptionsKey.ToString(CultureInfo.InvariantCulture),
            ScriptKind = file.ScriptKind,
            NodeID = SourceFileNodeID(file).ToString(CultureInfo.InvariantCulture),
        };
    });

    public static bool IsDescribedBy(this SourceFile sourceFile, SourceFileDescriptor descriptor)
    {
        SourceFileDescriptor own = Descriptor(sourceFile);
        return own.NodeID == descriptor.NodeID && own.FileName == descriptor.FileName && own.Path == descriptor.Path && own.ContentHash == descriptor.ContentHash
            && own.ParseOptionsKey == descriptor.ParseOptionsKey && own.ScriptKind == descriptor.ScriptKind;
    }

    public static NodeHandle Node(Node? node)
    {
        if (node is null)
        {
            return default;
        }
        SourceFile file = AstUtil.GetSourceFileOfNode(node);
        return new NodeHandle(EncoderUtil.GetNodeIndexTable(file).GetIndex(node), node.Kind, file, SourceFileNodeID(file));
    }

    /// <summary>
    /// The file that owns the identity of a symbol, or null if its snapshot does. Outputs of content mappers are in a cache
    /// whose files cannot be asked for by a key, so their symbols belong to the snapshot too.
    /// </summary>
    public static SourceFile? OwnerFile(Symbol symbol)
    {
        if ((symbol.Flags() & SymbolFlags.Transient) != 0)
        {
            return null;
        }
        SourceFile file = AstUtil.GetSourceFileOfSymbol(symbol);
        return file.IsContentMapped() ? null : file;
    }

    /// <summary>
    /// A reference to a symbol that does not register it: clients have it already, or ask for it with the method of the
    /// property.
    /// </summary>
    public static CompactSymbolReference? Reference(Symbol? symbol) => symbol is null ? null : new CompactSymbolReference
    {
        Id = AstUtil.GetSymbolId(symbol),
        File = OwnerFile(symbol) is { } file ? Descriptor(file).NodeID : "",
    };

    public static SymbolResponse FileSymbol(Symbol symbol)
    {
        SourceFile file = OwnerFile(symbol) ?? throw new InvalidOperationException("Expected a file-owned symbol");
        return Symbol(symbol, new SymbolReference { Id = AstUtil.GetSymbolId(symbol), Kind = SymbolOwnerKind.File, File = Descriptor(file) }, file);
    }

    public static SymbolResponse Symbol(Symbol symbol, SymbolReference reference, SourceFile? owner)
    {
        if (owner is not null)
        {
            // A client looks for these in the source file of the symbol.
            Debug.Assert(symbol.Parent() is not { } parent || OwnerFile(parent) == owner, "File-owned symbol parent belongs to another owner");
            Debug.Assert(symbol.ExportSymbol() is not { } exported || OwnerFile(exported) == owner, "File-owned export symbol belongs to another owner");
        }
        return new SymbolResponse
        {
            Reference = reference,
            Name = AstUtil.EscapeSymbolName(symbol.Name()),
            Flags = (uint)symbol.Flags(),
            CheckFlags = (uint)symbol.CheckFlags(),
            Parent = Reference(symbol.Parent()),
            ExportSymbol = Reference(symbol.ExportSymbol()),
            Declarations = symbol.Declarations() is { } declarations ? Array.ConvertAll(declarations, declaration => Declaration(declaration, owner)) : [],
            ValueDeclaration = symbol.ValueDeclaration() is { } value ? Declaration(value, owner) : default,
        };

        static NodeHandle Declaration(Node node, SourceFile? owner)
        {
            Debug.Assert(owner is null || AstUtil.GetSourceFileOfNode(node) == owner, "File-owned symbol declaration belongs to another source file");
            return Node(node);
        }
    }

    public static uint TypeID(Type? type) => type is null ? 0 : type.Id();

    public static uint[] TypeIDs(ReadOnlySpan<Type> types)
    {
        if (types.IsEmpty)
        {
            return [];
        }
        var ids = new uint[types.Length];
        for (int i = 0; i < ids.Length; i++)
        {
            ids[i] = types[i].Id();
        }
        return ids;
    }

    /// <summary>What a type has of its own; see <see cref="SnapshotData.Type"/> for what is registered with it.</summary>
    public static TypeResponse Type(Type t)
    {
        TypeFlags flags = t.Flags();
        var response = new TypeResponse { Id = t.Id(), Flags = (uint)flags };
        if (t.Alias() is { } alias)
        {
            response.AliasTypeArguments = TypeIDs(alias.TypeArguments());
        }
        if ((flags & TypeFlags.Freshable) != 0)
        {
            LiteralType literal = t.AsLiteralType();
            if ((flags & TypeFlags.Literal) != 0)
            {
                response.Value = LiteralValue(literal.Value());
            }
            response.FreshType = TypeID(literal.FreshType());
            response.RegularType = TypeID(literal.RegularType());
        }
        else if ((flags & TypeFlags.Object) != 0)
        {
            ObjectFlags objectFlags = t.ObjectFlags();
            response.ObjectFlags = (uint)objectFlags;
            response.IsTupleType = CheckerUtil.IsTupleType(t);
            if ((objectFlags & ObjectFlags.Reference) != 0)
            {
                if (CheckerUtil.IsTupleTypeTarget(t))
                {
                    TupleType tuple = t.AsTupleType();
                    response.ElementFlags = tuple.ElementFlags();
                    response.FixedLength = tuple.FixedLength();
                    response.TupleReadonly = tuple.IsReadonly();
                }
                response.Target = TypeID(t.AsTypeReference().Target());
            }
            if ((objectFlags & ObjectFlags.ClassOrInterface) != 0)
            {
                InterfaceType type = t.AsInterfaceType();
                response.TypeParameters = TypeIDs(type.TypeParameters());
                response.OuterTypeParameters = TypeIDs(type.OuterTypeParameters());
                response.LocalTypeParameters = TypeIDs(type.LocalTypeParameters());
                response.ThisType = TypeID(type.ThisType());
            }
        }
        else if ((flags & TypeFlags.UniqueESSymbol) != 0)
        {
            response.EscapedName = AstUtil.EscapeAllInternalSymbolNames(t.AsUniqueESSymbolType().Name());
        }
        else if ((flags & TypeFlags.UnionOrIntersection) != 0)
        {
            // The types themselves are asked for separately.
            response.Origin = (flags & TypeFlags.Union) != 0 ? TypeID(t.AsUnionType().Origin()) : 0;
        }
        else if ((flags & TypeFlags.Index) != 0)
        {
            response.Target = TypeID(t.AsIndexType().Target());
        }
        else if ((flags & TypeFlags.IndexedAccess) != 0)
        {
            IndexedAccessType type = t.AsIndexedAccessType();
            response.ObjectType = TypeID(type.ObjectType());
            response.IndexType = TypeID(type.IndexType());
        }
        else if ((flags & TypeFlags.Conditional) != 0)
        {
            ConditionalType type = t.AsConditionalType();
            response.CheckType = TypeID(type.CheckType());
            response.ExtendsType = TypeID(type.ExtendsType());
        }
        else if ((flags & TypeFlags.Substitution) != 0)
        {
            SubstitutionType type = t.AsSubstitutionType();
            response.BaseType = TypeID(type.BaseType());
            response.SubstConstraint = TypeID(type.SubstConstraint());
        }
        else if ((flags & TypeFlags.TemplateLiteral) != 0)
        {
            response.Texts = t.AsTemplateLiteralType().Texts();
        }
        else if ((flags & TypeFlags.StringMapping) != 0)
        {
            response.Target = TypeID(t.AsStringMappingType().Target());
        }
        else if ((flags & TypeFlags.TypeParameter) != 0)
        {
            response.IsThisType = t.AsTypeParameter().IsThisType();
        }
        else if ((flags & TypeFlags.Intrinsic) != 0)
        {
            response.IntrinsicName = t.AsIntrinsicType().IntrinsicName();
        }
        return response;
    }

    /// <summary>JSON has no number for what is not finite, and no bigint.</summary>
    public static object? LiteralValue(object? value) => value switch
    {
        string or bool => value,
        Number number => number.IsInf() ? number > 0 ? "+Infinity" : "-Infinity" : number.IsNaN() ? "NaN" : (double)number,
        PseudoBigInt bigint => bigint.ToString(),
        _ => null,
    };

    /// <summary>The opposite of <see cref="LiteralValue"/>, for numbers.</summary>
    public static Number NumberLiteralValue(object? value) => value switch
    {
        double number => new Number(number),
        "+Infinity" => JsNumUtil.Inf(1),
        "-Infinity" => JsNumUtil.Inf(-1),
        "NaN" => JsNumUtil.NaN(),
        string text => throw RequestException.Invalid($"invalid number literal value {SemverUtil.GoQuote(text)}"),
        _ => throw RequestException.Invalid($"invalid number literal value {GoValue(value)}"),
    };

    /// <summary>Go: <c>%v</c>.</summary>
    private static string GoValue(object? value)
    {
        switch (value)
        {
            case null:
                return "<nil>";
            case bool boolean:
                return boolean ? "true" : "false";
            case object?[] list:
                return "[" + string.Join(' ', Array.ConvertAll(list, GoValue)) + "]";
            case Dictionary<string, object?> map:
                string[] keys = [.. map.Keys];
                Array.Sort(keys, StringUtil.CompareCodePoints);
                return "map[" + string.Join(' ', Array.ConvertAll(keys, key => key + ":" + GoValue(map[key]))) + "]";
            default:
                return Convert.ToString(value, CultureInfo.InvariantCulture)!;
        }
    }

    public static ConfigFileResponse ConfigFile(ParsedCommandLine commandLine)
    {
        bool? compileOnSave = commandLine.CompileOnSave;
        if (compileOnSave is null && commandLine.Raw is OrderedMap<string, object?> raw)
        {
            compileOnSave = raw.GetOrZero("compileOnSave") as bool?;
        }
        return new ConfigFileResponse
        {
            FileNames = commandLine.FileNames(),
            Options = commandLine.CompilerOptions(),
            ProjectReferences = commandLine.ProjectReferences(),
            TypeAcquisition = commandLine.TypeAcquisition(),
            CompileOnSave = compileOnSave,
            Raw = commandLine.Raw,
            Errors = Diagnostics(commandLine.Errors),
        };
    }

    public static ProjectResponse Project(Project project) => new()
    {
        Id = project.ID(),
        Handle = project.Handle(),
        ConfigFileName = project.Kind == ProjectKind.Configured ? project.ConfigFileName() : null,
        CurrentDirectory = project.CurrentDirectory(),
        Dirty = project.IsDirty(),
        ParsedCommandLine = ConfigFile(project.CommandLine ?? throw new InvalidOperationException("NewProjectResponse called with unloaded project")),
    };

    public static PackageId? PackageID(in Module.PackageId id) => string.IsNullOrEmpty(id.Name) ? null : new PackageId
    {
        Name = id.Name,
        SubModuleName = id.SubModuleName ?? "",
        Version = id.Version ?? "",
        PeerDependencies = id.PeerDependencies ?? "",
    };

    public static DiagnosticResponse[] Diagnostics(IReadOnlyList<Diagnostic>? diagnostics)
    {
        if (diagnostics is null or { Count: 0 })
        {
            return [];
        }
        var result = new DiagnosticResponse[diagnostics.Count];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = Diagnostic(diagnostics[i]);
        }
        return result;
    }

    public static DiagnosticResponse Diagnostic(Diagnostic diagnostic) => Diagnostic(DiagnosticWriterUtil.WrapASTDiagnostic(diagnostic));

    private static DiagnosticResponse Diagnostic(ASTDiagnostic d)
    {
        var response = new DiagnosticResponse
        {
            Pos = d.Pos(),
            End = d.End(),
            Code = d.Code(),
            Category = d.Category(),
            Source = d.Source() ?? "",
            Text = d.Localize(Locale.Default),
            ReportsUnnecessary = d.Diagnostic.ReportsUnnecessary(),
            ReportsDeprecated = d.Diagnostic.ReportsDeprecated(),
            MessageChain = Nested(d.MessageChain()),
            RelatedInformation = Nested(d.RelatedInformation()),
        };
        if (d.File() is { } file)
        {
            int length = file.Text().Length;
            int pos = Math.Max(0, Math.Min(d.Pos(), length));
            int end = Math.Max(pos, Math.Min(d.End(), length));
            (int startLine, int startCharacter) = ScannerUtil.GetECMALineAndUTF16CharacterOfPosition(file, pos);
            (int endLine, int endCharacter) = ScannerUtil.GetECMALineAndUTF16CharacterOfPosition(file, end);
            response.FileName = file.FileName();
            response.Pos = pos;
            response.End = end;
            response.StartPosition = new DiagnosticPositionResponse { Line = startLine, Character = startCharacter };
            response.EndPosition = new DiagnosticPositionResponse { Line = endLine, Character = endCharacter };
            response.SourceLines = SourceLines(file, startLine, endLine);
        }
        return response;

        static DiagnosticResponse[] Nested(IDiagnostic[]? diagnostics) =>
            diagnostics is null ? [] : Array.ConvertAll(diagnostics, static d => Diagnostic((ASTDiagnostic)d));
    }

    /// <summary>All lines, or of many the first two and the last two.</summary>
    private static DiagnosticSourceLineResponse[] SourceLines(FileLike file, int firstLine, int lastLine)
    {
        int[] lineMap = file.ECMALineMap();
        if (lineMap.Length == 0)
        {
            return [];
        }
        int count = lastLine - firstLine + 1;
        bool isLong = count > 4;
        var result = new DiagnosticSourceLineResponse[isLong ? 4 : count];
        string text = file.Text();
        for (int i = 0; i < result.Length; i++)
        {
            int line = isLong && i >= 2 ? lastLine - 3 + i : firstLine + i;
            int end = line + 1 < lineMap.Length ? lineMap[line + 1] : text.Length;
            result[i] = new DiagnosticSourceLineResponse { Line = line, Text = text[lineMap[line]..end] };
        }
        return result;
    }

    /// <summary>Go: <c>(*DiagnosticResponse).ToDiagnostic</c>, for those that a client makes: there is no file.</summary>
    public static Diagnostic ToDiagnostic(this DiagnosticResponse d) => AstUtil.NewDiagnosticFromText(
        null!, new TextRange(d.Pos, d.End), d.Code, d.Category, d.Text, ToDiagnostics(d.MessageChain), ToDiagnostics(d.RelatedInformation), d.ReportsUnnecessary, d.ReportsDeprecated);

    public static List<Diagnostic> ToDiagnostics(DiagnosticResponse?[] diagnostics)
    {
        var result = new List<Diagnostic>(diagnostics.Length);
        foreach (DiagnosticResponse? d in diagnostics)
        {
            result.Add(d!.ToDiagnostic());
        }
        return result;
    }
}

/// <summary>
/// An error that the request is answered with. Go returns errors from function to function, this is thrown to
/// <see cref="Session.HandleRequest"/>, which returns it to the connection.
/// </summary>
internal sealed class RequestException(Exception error) : Exception(error.Message)
{
    public Exception Error => error;

    /// <summary>The client asked for something that is not there or that makes no sense.</summary>
    public static RequestException Client(string message) => new(GoErrors.Errorf("api: client error: " + message, Session.ErrClientError));

    public static RequestException Client(Exception cause) => new(GoErrors.Errorf("api: client error: " + cause.Message, Session.ErrClientError, cause));

    public static RequestException Client(string message, Exception cause) => new(GoErrors.Errorf($"api: client error: {message}: {cause.Message}", Session.ErrClientError, cause));

    public static RequestException Invalid(string message) => new(GoErrors.Errorf("api: invalid request: " + message, Session.ErrInvalidRequest));
}
