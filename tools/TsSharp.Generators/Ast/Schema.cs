// Port of TypeScript v7.1.2: tools/scripts/tsc/schema.ts (SchemaAPI and the type model).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace TsSharp.Generators.Ast;

internal enum BaseTypeKind { List, Primitive, Kind, Node }

internal enum TypeKind { Alias, List, Primitive, Kind, Node, TypeParameter, Union }

internal sealed class MemberDef
{
    public required string Name;
    public string[]? Type; // null when absent (inherited members may omit it)
    public bool TypeIsArray;
    public bool? Optional;
    public string? List;
    public string? Visit;
    public string? TypeGuard;
    public bool Private;
    public bool? Inherited;
    public bool GoOnly;
    public bool NoGo;
    public bool NoTS;
    public bool NoFactory;
    public string? Bitmask;

    public static MemberDef Parse(string name, JsonObject o) => new()
    {
        Name = name,
        Type = o["type"] switch
        {
            null => null,
            JsonArray a => a.Select(x => (string)x!).ToArray(),
            var v => [(string)v!],
        },
        TypeIsArray = o["type"] is JsonArray,
        Optional = (bool?)o["optional"],
        List = (string?)o["list"],
        Visit = (string?)o["visit"],
        TypeGuard = (string?)o["typeGuard"],
        Private = (bool?)o["private"] ?? false,
        Inherited = (bool?)o["inherited"],
        GoOnly = (bool?)o["goOnly"] ?? false,
        NoGo = (bool?)o["noGo"] ?? false,
        NoTS = (bool?)o["noTS"] ?? false,
        NoFactory = (bool?)o["noFactory"] ?? false,
        Bitmask = (string?)o["bitmask"],
    };
}

internal sealed record TypeParameterDef(string Name, string Constraint, string? Default);

internal sealed class NodeDef
{
    public string[]? Kind;
    public bool KindIsArray;
    public string[] Extends = [];
    public List<MemberDef> Members = [];
    public bool GenerateSubtreeFacts;
    public bool Arena;
    public bool HandWritten;
    public bool HandWrittenVisitor;
    public List<TypeParameterDef> TypeParameters = [];
    public List<KeyValuePair<string, string>> InstantiationAliases = [];
}

internal sealed class BaseEntry
{
    public string? Brand;
    public string[] Extends = [];
    public List<MemberDef> Fields = [];
}

internal sealed record KindElementInfo(string? Name, string? Comment);

internal sealed record KindMarkerInfo(string Name, string Value);

internal sealed record KindAliasInfo(string Name, List<string> Members, (string First, string Last)? Range);

internal sealed record KindGuardInfo(string AliasName, string GuardName, bool IsRange, string First, string Last, List<string> Members);

internal abstract class SType
{
    protected readonly SchemaApi Api;
    protected SType(SchemaApi api) => Api = api;
    public abstract TypeKind Kind { get; }
    public abstract BaseTypeKind BaseKind();
}

internal sealed class PrimitiveType(SchemaApi api, string name) : SType(api)
{
    public string Name { get; } = name;
    public override TypeKind Kind => TypeKind.Primitive;
    public override BaseTypeKind BaseKind() => BaseTypeKind.Primitive;
}

internal sealed class KindType(SchemaApi api, string value) : SType(api)
{
    public string Value { get; } = value;
    public override TypeKind Kind => TypeKind.Kind;
    public override BaseTypeKind BaseKind() => BaseTypeKind.Kind;
    public string Name => Value.StartsWith("SyntaxKind.", StringComparison.Ordinal) ? Value["SyntaxKind.".Length..] : Value;
}

internal sealed class NodeType(SchemaApi api, string name) : SType(api)
{
    private List<MemberInfo>? _members;
    private List<MemberInfo>? _fields;
    private readonly Dictionary<string, MemberInfo?> _inheritedFieldCache = [];

    public string Name { get; } = name;
    public override TypeKind Kind => TypeKind.Node;
    public override BaseTypeKind BaseKind() => BaseTypeKind.Node;
    public string Key => Name;
    public bool IsConcrete => Def != null;
    public bool IsBase => Entry != null;
    public NodeDef? Def => Api.GetNodeDef(Name);
    public BaseEntry? Entry => Api.Bases.TryGetValue(Name, out var e) ? e : null;

    public string SyntaxKindName
    {
        get
        {
            var kind = Def?.Kind;
            if (kind != null && Def!.KindIsArray) return kind[0];
            return kind?[0] ?? Name;
        }
    }

    public string[] ExtendsKeys => Def?.Extends ?? Entry?.Extends ?? [];

    public List<NodeType> Extends => ExtendsKeys.Select(Api.GetBase).Where(b => b != null).Select(b => b!).ToList();

    public List<MemberInfo> Members => _members ??= (Def?.Members ?? []).Select(m => new MemberInfo(Api, m.Name, m, this)).ToList();

    public List<string> KindAliases => Def?.Kind != null && Def.KindIsArray ? Def.Kind.Skip(1).ToList() : [];

    public string? Brand => Entry?.Brand;

    public List<MemberInfo> Fields => _fields ??= (Entry?.Fields ?? []).Select(f => new MemberInfo(Api, f.Name, f, null)).ToList();

    public bool Arena => Def?.Arena ?? false;
    public bool HandWritten => Def?.HandWritten ?? false;
    public bool HandWrittenVisitor => Def?.HandWrittenVisitor ?? false;
    public bool GenerateSubtreeFacts => Def?.GenerateSubtreeFacts ?? false;
    public List<TypeParameterDef> TypeParameters => Def?.TypeParameters ?? [];
    public List<KeyValuePair<string, string>> InstantiationAliases => Def?.InstantiationAliases ?? [];

    public SType KindTypeOf => KindMember()?.DeclaredType ?? Api.KindTypeOf("SyntaxKind." + SyntaxKindName);

    public MemberInfo? KindMember() => Members.FirstOrDefault(m => m.Name is "Kind" or "kind");

    public MemberInfo? Field(string name) => Fields.FirstOrDefault(f => f.Name == name);

    public MemberInfo? InheritedField(string name)
    {
        if (_inheritedFieldCache.TryGetValue(name, out var cached)) return cached;
        foreach (var b in Extends)
        {
            var direct = b.Field(name);
            if (direct != null) { _inheritedFieldCache[name] = direct; return direct; }
            var inherited = b.InheritedField(name);
            if (inherited != null) { _inheritedFieldCache[name] = inherited; return inherited; }
        }
        _inheritedFieldCache[name] = null;
        return null;
    }

    public bool IsMultiKind() => KindTypes().Count > 1;

    public List<KindType> KindTypes()
    {
        List<KindType> Collect(SType type) => type switch
        {
            KindType k => k.Value == "Kind" ? [] : [k],
            UnionType u => u.Types.SelectMany(Collect).ToList(),
            AliasType a => Collect(a.Resolved),
            TypeParameterType tp => Collect(tp.Constraint),
            _ => [],
        };
        var kindTypes = Collect(KindTypeOf);
        if (kindTypes.Count == 0) return [Api.KindTypeOf("SyntaxKind." + SyntaxKindName)];
        // [...new Map(kindTypes.map(type => [type.value, type])).values()] — dedupe, first position wins
        var seen = new HashSet<string>();
        var result = new List<KindType>();
        foreach (var k in kindTypes)
        {
            if (seen.Add(k.Value)) result.Add(k);
        }
        return result;
    }

    /// <summary>All SyntaxKind types for this node, including kindAliases.</summary>
    public List<KindType> AllKinds() => [.. KindTypes(), .. KindAliases.Select(a => Api.KindTypeOf("SyntaxKind." + a))];
}

internal sealed class TypeParameterType(SchemaApi api, string name, SType constraint) : SType(api)
{
    public string Name { get; } = name;
    public SType Constraint { get; } = constraint;
    public override TypeKind Kind => TypeKind.TypeParameter;
    public override BaseTypeKind BaseKind() => Constraint.BaseKind();
}

internal sealed class AliasType(SchemaApi api, string name, SType resolved, bool resolveAsNode) : SType(api)
{
    public string Name { get; } = name;
    public SType Resolved { get; } = resolved;
    public bool ResolveAsNode { get; } = resolveAsNode;
    public override TypeKind Kind => TypeKind.Alias;
    public override BaseTypeKind BaseKind() => Resolved.BaseKind();
}

internal sealed class UnionType(SchemaApi api, List<SType> types) : SType(api)
{
    public List<SType> Types { get; } = types;
    public override TypeKind Kind => TypeKind.Union;

    public override BaseTypeKind BaseKind()
    {
        var kinds = Types.Select(t => t.BaseKind()).Distinct().ToList();
        if (kinds.Count == 1) return Types[0].BaseKind();
        if (Types.Any(t => t.BaseKind() is BaseTypeKind.List or BaseTypeKind.Node)) return BaseTypeKind.Node;
        if (Types.Any(t => t.BaseKind() == BaseTypeKind.Kind)) return BaseTypeKind.Kind;
        return BaseTypeKind.Primitive;
    }
}

internal sealed class ListType(SchemaApi api, SType elementType, string listKind) : SType(api)
{
    public SType ElementType { get; } = elementType;
    public string ListKind { get; } = listKind; // "NodeList" | "ModifierList" | "raw"
    public override TypeKind Kind => TypeKind.List;
    public override BaseTypeKind BaseKind() => ElementType.BaseKind() == BaseTypeKind.Node ? BaseTypeKind.List : ElementType.BaseKind();
}

internal sealed class MemberInfo
{
    private readonly SchemaApi _api;
    private readonly MemberDef? _member;
    private readonly MemberDef? _field;
    private MemberInfo? _inheritedFieldCache;
    private bool _inheritedFieldComputed;

    public NodeType? Node { get; }
    public string Name { get; }

    public MemberInfo(SchemaApi api, string name, MemberDef source, NodeType? node)
    {
        _api = api;
        Name = name;
        if (node != null) _member = source;
        else _field = source;
        Node = node;
    }

    public SType DeclaredType => _api.ResolveType(RawType, Node?.Def, false, RawTypeIsArray);

    public SType Type => ListKind != null ? _api.ListTypeOf(DeclaredType, ListKind) : DeclaredType;

    public string[] RawType
    {
        get
        {
            if (_field != null) return _field.Type!;
            if (_member != null && _member.Inherited != true) return _member.Type!;
            if (_member?.Inherited == true && _member.Type != null) return _member.Type;
            if (InheritedField != null) return InheritedField.RawType;
            if (_member != null) return _member.Type!;
            throw new InvalidOperationException($"Member {Name} has no raw type source");
        }
    }

    public bool RawTypeIsArray
    {
        get
        {
            if (_field != null) return _field.TypeIsArray;
            if (_member != null && _member.Inherited != true) return _member.TypeIsArray;
            if (_member?.Inherited == true && _member.Type != null) return _member.TypeIsArray;
            if (InheritedField != null) return InheritedField.RawTypeIsArray;
            return _member?.TypeIsArray ?? false;
        }
    }

    public string? ListKind
    {
        get
        {
            if (_field != null) return _field.List;
            if (_member != null && _member.Inherited != true) return _member.List;
            return InheritedField?.ListKind;
        }
    }

    public bool Optional => _field?.Optional ?? _member?.Optional ?? InheritedField?.Optional ?? false;

    public bool Inherited => _member?.Inherited ?? false;

    public bool Private
    {
        get
        {
            if (_field?.Private == true) return true;
            if (_member?.Private == true) return true;
            return InheritedField?.Private ?? false;
        }
    }

    public bool GoOnly => _field?.GoOnly ?? _member?.GoOnly ?? false;

    public bool NoGo => _field?.NoGo ?? _member?.NoGo ?? false;

    public bool NoTS => GoOnly || (_field?.NoTS ?? _member?.NoTS ?? false);

    public bool NoFactory => GoOnly || (_field?.NoFactory ?? false) || (_member?.NoFactory ?? false);

    public string? Visit => _member?.Visit ?? _field?.Visit ?? InheritedField?.Visit;

    public string? Bitmask => _member?.Bitmask;

    public MemberInfo? InheritedField
    {
        get
        {
            if (_member?.Inherited != true || Node == null) return null;
            if (!_inheritedFieldComputed)
            {
                _inheritedFieldCache = Node.InheritedField(Name);
                _inheritedFieldComputed = true;
            }
            return _inheritedFieldCache;
        }
    }

    public bool IsKindParam()
    {
        if (_member == null || Node == null) return false;
        if (Name is not ("Kind" or "kind")) return false;
        return DeclaredType.BaseKind() == BaseTypeKind.Kind;
    }

    public bool IsChild()
    {
        if (_member == null || Node == null) return false;
        return Type.BaseKind() is BaseTypeKind.List or BaseTypeKind.Node;
    }

    /// <summary>Go parameter name: uncapitalized, with Go keyword avoidance.</summary>
    public string GoParamName()
    {
        var name = _api.Uncapitalize(Name);
        return name switch
        {
            "type" => "typeNode",
            "default" => "defaultNode",
            "case" => "caseNode",
            _ => name,
        };
    }
}

internal sealed class SchemaApi
{
    public readonly List<KeyValuePair<string, BaseEntry>> BaseList = [];
    public readonly Dictionary<string, BaseEntry> Bases = [];
    public readonly List<KeyValuePair<string, NodeDef>> DefinitionList = [];
    public readonly Dictionary<string, NodeDef> Definitions = [];
    public readonly List<KeyValuePair<string, JsonNode>> NodeAliasList = [];
    public readonly Dictionary<string, JsonNode> NodeAliases = [];
    public readonly List<KeyValuePair<string, string>> ListAliasList = [];
    public readonly Dictionary<string, string> ListAliasMap = [];
    public readonly List<KindElementInfo> KindElementList = [];
    public readonly List<KindMarkerInfo> KindMarkerList = [];
    private readonly List<KeyValuePair<string, JsonNode>> _kindAliasRaw = [];
    private List<KindAliasInfo>? _kindAliases;

    private readonly Dictionary<string, string> _listAliasNameMap = [];
    private readonly Dictionary<string, string> _instantiationAliasMap = [];
    private readonly Dictionary<string, (string? AliasName, string NodeName)> _syntaxKindToNodeInfo = [];
    private readonly Dictionary<string, PrimitiveType> _primitiveTypeMap = [];
    private readonly Dictionary<string, KindType> _kindTypeMap = [];
    private readonly Dictionary<string, NodeType> _nodeTypeMap = [];
    private readonly Dictionary<string, ListType> _listTypeMap = [];
    private readonly Dictionary<string, UnionType> _unionTypeMap = [];
    private readonly Dictionary<string, AliasType> _aliasTypeMap = [];
    private readonly Dictionary<string, TypeParameterType> _typeParameterTypeMap = [];

    private static readonly HashSet<string> s_primitiveTypes =
        ["any", "bool", "boolean", "int", "ModifierFlags", "NodeFlags", "string", "TokenFlags"];

    public SchemaApi(JsonObject schema)
    {
        foreach (var (name, value) in (JsonObject)schema["bases"]!)
        {
            var o = (JsonObject)value!;
            var entry = new BaseEntry
            {
                Brand = (string?)o["brand"],
                Extends = o["extends"] is JsonArray ea ? ea.Select(x => (string)x!).ToArray() : [],
            };
            if (o["fields"] is JsonObject fields)
            {
                foreach (var (fname, fvalue) in fields) entry.Fields.Add(MemberDef.Parse(fname, (JsonObject)fvalue!));
            }
            BaseList.Add(new(name, entry));
            Bases[name] = entry;
        }

        var nodes = (JsonObject)schema["nodes"]!;
        foreach (var (name, value) in (JsonObject)nodes["definitions"]!)
        {
            var o = (JsonObject)value!;
            var def = new NodeDef
            {
                Kind = o["kind"] switch
                {
                    null => null,
                    JsonArray a => a.Select(x => (string)x!).ToArray(),
                    var v => [(string)v!],
                },
                KindIsArray = o["kind"] is JsonArray,
                Extends = o["extends"] is JsonArray ea ? ea.Select(x => (string)x!).ToArray() : [],
                GenerateSubtreeFacts = (bool?)o["generateSubtreeFacts"] ?? false,
                Arena = (bool?)o["arena"] ?? false,
                HandWritten = (bool?)o["handWritten"] ?? false,
                HandWrittenVisitor = (bool?)o["handWrittenVisitor"] ?? false,
            };
            if (o["members"] is JsonArray members)
            {
                foreach (var m in members)
                {
                    var mo = (JsonObject)m!;
                    def.Members.Add(MemberDef.Parse((string)mo["name"]!, mo));
                }
            }
            if (o["typeParameters"] is JsonArray tps)
            {
                foreach (var tp in tps)
                {
                    def.TypeParameters.Add(new((string)tp!["name"]!, (string)tp["constraint"]!, (string?)tp["default"]));
                }
            }
            if (o["instantiationAliases"] is JsonObject ias)
            {
                foreach (var (an, av) in ias) def.InstantiationAliases.Add(new(an, (string)av!));
            }
            DefinitionList.Add(new(name, def));
            Definitions[name] = def;
        }

        foreach (var (name, value) in (JsonObject)nodes["aliases"]!)
        {
            NodeAliasList.Add(new(name, value!));
            NodeAliases[name] = value!;
        }

        if (nodes["listAliases"] is JsonObject listAliases)
        {
            foreach (var (name, value) in listAliases)
            {
                ListAliasList.Add(new(name, (string)value!));
                ListAliasMap[name] = (string)value!;
            }
        }

        if (schema["kinds"] is JsonObject kinds)
        {
            foreach (var e in (JsonArray)kinds["elements"]!)
            {
                if (e is JsonValue v) KindElementList.Add(new((string)v!, null));
                else KindElementList.Add(new((string?)e!["name"], (string?)e["comment"]));
            }
            foreach (var m in (JsonArray)kinds["markers"]!)
            {
                KindMarkerList.Add(new((string)m!["name"]!, (string)m["value"]!));
            }
            if (kinds["aliases"] is JsonObject ka)
            {
                foreach (var (name, value) in ka) _kindAliasRaw.Add(new(name, value!));
            }
        }

        // constructor body of SchemaAPI
        foreach (var (aliasName, elementType) in ListAliasList)
        {
            _listAliasNameMap[TypeCacheKey(ResolveType([elementType], null))] = aliasName;
        }
        foreach (var (nodeName, nodeDef) in DefinitionList)
        {
            foreach (var (aliasName, _) in nodeDef.InstantiationAliases)
            {
                _instantiationAliasMap[aliasName] = nodeName;
            }
            foreach (var (aliasName, typeArg) in nodeDef.InstantiationAliases)
            {
                if (HasKindAlias(typeArg))
                {
                    foreach (var kindType in ExpandKindAliasMembers(typeArg))
                    {
                        _syntaxKindToNodeInfo.TryAdd(kindType.Name, (aliasName, nodeName));
                    }
                }
                else
                {
                    _syntaxKindToNodeInfo.TryAdd(typeArg, (aliasName, nodeName));
                }
            }
            var primaryKind = nodeDef.Kind != null ? nodeDef.Kind[0] : nodeName;
            _syntaxKindToNodeInfo.TryAdd(primaryKind, (null, nodeName));
            if (nodeDef.Kind != null && nodeDef.KindIsArray)
            {
                foreach (var k in nodeDef.Kind.Skip(1)) _syntaxKindToNodeInfo.TryAdd(k, (null, nodeName));
            }
        }
    }

    // ── String helpers ──

    public string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    public string Uncapitalize(string s)
    {
        if (s.StartsWith("JSDoc", StringComparison.Ordinal)) return "jsdoc" + s[5..];
        return s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s[1..];
    }

    public List<NodeType> BasesList() => BaseList.Select(kv => GetBase(kv.Key)!).ToList();

    public NodeType? GetBase(string key) => Bases.ContainsKey(key) ? NodeTypeOf(key) : null;

    public List<NodeType> Nodes() => DefinitionList.Select(kv => NodeTypeOf(kv.Key)).ToList();

    public NodeType? GetNode(string key) => Definitions.ContainsKey(key) ? NodeTypeOf(key) : null;

    public bool HasNode(string key) => Definitions.ContainsKey(key);

    public NodeDef? GetNodeDef(string key) => Definitions.TryGetValue(key, out var d) ? d : null;

    public List<KindElementInfo> KindElements() => KindElementList;

    public List<KindMarkerInfo> KindMarkers() => KindMarkerList;

    public string ResolveKindMarkerValue(string name)
    {
        var marker = KindMarkerList.FirstOrDefault(m => m.Name == name);
        if (marker != null) return ResolveKindMarkerValue(marker.Value);
        return name;
    }

    public List<KindAliasInfo> KindAliases()
    {
        if (_kindAliases != null) return _kindAliases;
        var result = new List<KindAliasInfo>();
        foreach (var (name, value) in _kindAliasRaw)
        {
            if (value is JsonArray arr)
            {
                result.Add(new(name, arr.Select(x => (string)x!).ToList(), null));
                continue;
            }
            var range = (JsonArray)value["range"]!;
            var first = (string)range[0]!;
            var last = (string)range[1]!;
            var elements = KindElementList.Where(e => e.Name != null).Select(e => e.Name!).ToList();
            var firstIdx = elements.IndexOf(ResolveKindMarkerValue(first));
            var lastIdx = elements.IndexOf(ResolveKindMarkerValue(last));
            if (firstIdx == -1 || lastIdx == -1) throw new InvalidOperationException($"Range alias {name}: could not resolve range [{first}, {last}]");
            result.Add(new(name, elements.GetRange(firstIdx, lastIdx - firstIdx + 1), (first, last)));
        }
        return _kindAliases = result;
    }

    public bool HasKindAlias(string name) => _kindAliasRaw.Any(a => a.Key == name);

    public KindAliasInfo? GetKindAlias(string name) => KindAliases().FirstOrDefault(a => a.Name == name);

    public static string KindGuardName(string aliasName)
    {
        // `is${aliasName.replace("Syntax", "")}` — JS replace with a string replaces the first occurrence only
        var idx = aliasName.IndexOf("Syntax", StringComparison.Ordinal);
        var replaced = idx < 0 ? aliasName : aliasName.Remove(idx, "Syntax".Length);
        return "is" + replaced;
    }

    public List<KindGuardInfo> KindGuards() => KindAliases().Select(a =>
    {
        var guardName = KindGuardName(a.Name);
        return a.Range is { } r
            ? new KindGuardInfo(a.Name, guardName, true, r.First, r.Last, [])
            : new KindGuardInfo(a.Name, guardName, false, "", "", a.Members);
    }).ToList();

    public bool HasKindElement(string name) => KindElementList.Any(e => e.Name == name);

    public List<KindType> ExpandKindAliasMembers(string name)
    {
        var alias = GetKindAlias(name);
        if (alias == null) return [KindTypeOf("SyntaxKind." + name)];
        var result = new List<KindType>();
        foreach (var member in alias.Members)
        {
            if (HasKindAlias(member)) result.AddRange(ExpandKindAliasMembers(member));
            else result.Add(KindTypeOf("SyntaxKind." + member));
        }
        return result;
    }

    public SType? ResolveNodeTypeForSyntaxKind(string syntaxKindName)
    {
        if (!_syntaxKindToNodeInfo.TryGetValue(syntaxKindName, out var info)) return null;
        if (info.AliasName != null) return AliasTypeOf(info.AliasName, NodeTypeOf(info.NodeName), false);
        return NodeTypeOf(info.NodeName);
    }

    public SType ResolveType(string[] typeName, NodeDef? node, bool resolveAsNode = false, bool isArray = false)
    {
        if (isArray || typeName.Length > 1)
        {
            return UnionTypeOf(typeName.Select(t => ResolveType([t], node, resolveAsNode)).ToList());
        }
        return ResolveType(typeName[0], node, resolveAsNode);
    }

    public SType ResolveType(string typeName, NodeDef? node, bool resolveAsNode = false)
    {
        if (node != null && node.TypeParameters.Count > 0)
        {
            foreach (var tp in node.TypeParameters)
            {
                if (tp.Name == typeName)
                {
                    var nodeKey = DefinitionList.First(kv => kv.Value == node).Key;
                    var constraint = tp.Constraint == typeName ? (SType)PrimitiveTypeOf(typeName) : ResolveType(tp.Constraint, node);
                    return TypeParameterTypeOf(nodeKey, typeName, constraint);
                }
            }
        }

        if (HasKindAlias(typeName))
        {
            if (resolveAsNode)
            {
                var kindMembers = ExpandKindAliasMembers(typeName);
                return UnionTypeOf(kindMembers.Select(k => ResolveNodeTypeForSyntaxKind(k.Name)
                    ?? throw new InvalidOperationException($"Kind alias member \"{k.Name}\" (from \"{typeName}\") does not resolve to a node type")).ToList());
            }
            return AliasTypeOf(typeName, UnionTypeOf([.. ExpandKindAliasMembers(typeName)]), false);
        }

        if (typeName == "Kind" || typeName.StartsWith("SyntaxKind.", StringComparison.Ordinal)) return KindTypeOf(typeName);

        if (typeName == "Node") return NodeTypeOf(typeName);

        if (s_primitiveTypes.Contains(typeName)) return PrimitiveTypeOf(typeName);

        if (ListAliasMap.TryGetValue(typeName, out var listAliasTarget))
        {
            return AliasTypeOf(typeName, ListTypeOf(ResolveType(listAliasTarget, node), "NodeList"), false);
        }

        if (_instantiationAliasMap.TryGetValue(typeName, out var instantiationNode))
        {
            return AliasTypeOf(typeName, NodeTypeOf(instantiationNode), false);
        }

        if (NodeAliases.TryGetValue(typeName, out var alias))
        {
            if (alias is JsonArray arr)
            {
                return AliasTypeOf(typeName, UnionTypeOf(arr.Select(t => ResolveType((string)t!, node, true)).ToList()), true);
            }
            return AliasTypeOf(typeName, NodeTypeOf((string)alias["base"]!), false);
        }

        if (Definitions.ContainsKey(typeName)) return NodeTypeOf(typeName);

        if (Bases.ContainsKey(typeName)) return NodeTypeOf(typeName);

        return PrimitiveTypeOf(typeName);
    }

    public PrimitiveType PrimitiveTypeOf(string name)
    {
        if (!_primitiveTypeMap.TryGetValue(name, out var t)) _primitiveTypeMap[name] = t = new PrimitiveType(this, name);
        return t;
    }

    public KindType KindTypeOf(string value)
    {
        if (!_kindTypeMap.TryGetValue(value, out var t)) _kindTypeMap[value] = t = new KindType(this, value);
        return t;
    }

    public NodeType NodeTypeOf(string name)
    {
        if (!_nodeTypeMap.TryGetValue(name, out var t)) _nodeTypeMap[name] = t = new NodeType(this, name);
        return t;
    }

    public ListType ListTypeOf(SType elementType, string listKind)
    {
        var key = listKind + ":" + TypeCacheKey(elementType);
        if (!_listTypeMap.TryGetValue(key, out var t)) _listTypeMap[key] = t = new ListType(this, elementType, listKind);
        return t;
    }

    public UnionType UnionTypeOf(List<SType> types)
    {
        var key = string.Join("|", types.Select(TypeCacheKey));
        if (!_unionTypeMap.TryGetValue(key, out var t)) _unionTypeMap[key] = t = new UnionType(this, types);
        return t;
    }

    public AliasType AliasTypeOf(string name, SType resolved, bool resolveAsNode)
    {
        var key = name + ":" + TypeCacheKey(resolved);
        if (!_aliasTypeMap.TryGetValue(key, out var t)) _aliasTypeMap[key] = t = new AliasType(this, name, resolved, resolveAsNode);
        return t;
    }

    public TypeParameterType TypeParameterTypeOf(string nodeKey, string name, SType constraint)
    {
        var key = nodeKey + ":" + name + ":" + TypeCacheKey(constraint);
        if (!_typeParameterTypeMap.TryGetValue(key, out var t)) _typeParameterTypeMap[key] = t = new TypeParameterType(this, name, constraint);
        return t;
    }

    public string? GetInstantiationNodeName(string name) => _instantiationAliasMap.TryGetValue(name, out var n) ? n : null;

    public string? ListAliasName(SType elementType) => _listAliasNameMap.TryGetValue(TypeCacheKey(elementType), out var n) ? n : null;

    private string TypeCacheKey(SType type) => type switch
    {
        PrimitiveType p => "primitive:" + p.Name,
        KindType k => "kind:" + k.Value,
        NodeType n => "node:" + n.Name,
        AliasType a => "alias:" + a.Name + ":" + TypeCacheKey(a.Resolved),
        ListType l => "list:" + l.ListKind + ":" + TypeCacheKey(l.ElementType),
        TypeParameterType tp => "typeParameter:" + tp.Name + ":" + TypeCacheKey(tp.Constraint),
        UnionType u => "union:" + string.Join("|", u.Types.Select(TypeCacheKey)),
        _ => throw new InvalidOperationException(),
    };
}
