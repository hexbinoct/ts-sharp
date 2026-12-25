// C# counterpart of TypeScript v7.1.2: tools/scripts/tsc/generate-go-ast.ts (emitters).
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TsSharp.Generators.Ast;

internal static partial class AstGenerator
{
    private const string VisitorConstraint = "where TVisitor : struct, INodeVisitor, allows ref struct";

    private static void FileStart(CodeWriter w, string goFile, params string[] usings)
    {
        foreach (var line in string.Format(CultureInfo.InvariantCulture, Header, goFile).Split('\n')) w.Raw(line);
        w.Line("#nullable disable");
        foreach (var u in usings) w.Line("using " + u + ";");
        w.Line();
        w.Line("namespace TsSharp.Ast;");
        w.Line();
    }

    private static void Section(CodeWriter w, string title)
    {
        w.Line("// ──────────────────────────────────────────────────────────────────────");
        w.Line("// " + title);
        w.Line("// ──────────────────────────────────────────────────────────────────────");
        w.Line();
    }

    private static Dictionary<string, int>? s_kindValues;

    private static Dictionary<string, int> KindValues()
    {
        if (s_kindValues != null) return s_kindValues;
        var values = new Dictionary<string, int>();
        var i = 0;
        foreach (var e in s_api.KindElements())
        {
            if (e.Name != null) values[e.Name] = i++;
        }
        values["Count"] = i;
        values["kindFlowSwitchClauseData"] = i + 1;
        values["kindFlowReduceLabelData"] = i + 2;
        foreach (var m in s_api.KindMarkers()) values[m.Name] = values[s_api.ResolveKindMarkerValue(m.Value)];
        return s_kindValues = values;
    }

    private static int KindTableLength => KindValues()["kindFlowReduceLabelData"] + 1;

    private static int KindValueOf(string kindConst) => KindValues()[kindConst["Kind.".Length..]];

    private static string CaseLabels(IEnumerable<string> kinds) => string.Join(" ", kinds.Select(k => "case " + k + ":"));

    private static void WriteKindCheck(CodeWriter w, NodeType node, string expression, string message)
    {
        var kinds = CanonicalKinds(node);
        if (kinds.Count == 1)
        {
            w.Open($"if ({expression} != {kinds[0]})");
            w.Line($"throw new InvalidOperationException(\"{message}\");");
            w.Close();
        }
        else
        {
            w.Open($"switch ({expression})");
            w.Line(CaseLabels(kinds));
            w.Push();
            w.Line("break;");
            w.Pop();
            w.Line("default:");
            w.Push();
            w.Line($"throw new InvalidOperationException(\"{message}\");");
            w.Pop();
            w.Close();
        }
    }

    // ────────────────────────────────────────────────────────────────────────
    // Kind.Generated.cs (kind_generated.go + kind_stringer_generated.go + kind alias guards)
    // ────────────────────────────────────────────────────────────────────────

    private static string GenerateKind()
    {
        var w = new CodeWriter();
        FileStart(w, "kind_generated.go, kind_stringer_generated.go and the kind alias guards of ast_generated.go", "System", "System.Globalization");

        var defined = new HashSet<string>(s_api.KindElements().Where(e => e.Name != null).Select(e => e.Name!));
        var markerNames = new HashSet<string>(s_api.KindMarkers().Select(m => m.Name));
        foreach (var m in s_api.KindMarkers())
        {
            if (!defined.Contains(m.Value) && !markerNames.Contains(m.Value)) throw new InvalidOperationException($"Kind marker {m.Name} references undefined kind or marker \"{m.Value}\"");
        }
        foreach (var a in s_api.KindAliases())
        {
            foreach (var m in a.Members)
            {
                if (!defined.Contains(m) && !s_api.HasKindAlias(m)) throw new InvalidOperationException($"Kind union {a.Name} references undefined kind or union \"{m}\"");
            }
        }

        w.Line("/// <summary>Go: <c>type Kind int16</c>. Values and order are identical to kind_generated.go.</summary>");
        w.Open("public enum Kind : short");
        var value = 0;
        foreach (var e in s_api.KindElements())
        {
            if (e.Name == null)
            {
                w.Line("// " + e.Comment);
                continue;
            }
            var trailing = e.Comment != null ? " // " + e.Comment : "";
            w.Line($"{e.Name} = {value},{trailing}");
            value++;
        }
        w.Line($"Count = {value},");
        w.Line("// Synthetic flow-data kinds (Go: unexported constants in flow.go, KindCount + 1 + iota)");
        w.Line($"kindFlowSwitchClauseData = {value + 1},");
        w.Line($"kindFlowReduceLabelData = {value + 2},");
        w.Line("// Markers");
        foreach (var m in s_api.KindMarkers()) w.Line($"{m.Name} = {m.Value},");
        w.Close();
        w.Line();

        w.Line("/// <summary>Go stringer for Kind (kind_stringer_generated.go). Enum.ToString is ambiguous for marker aliases.</summary>");
        w.Open("public static class KindExtensions");
        w.Open("private static readonly string[] s_names =");
        foreach (var e in s_api.KindElements())
        {
            if (e.Name != null) w.Line($"\"Kind{e.Name}\",");
        }
        w.Line("\"KindCount\",");
        w.Line("\"kindFlowSwitchClauseData\",");
        w.Line("\"kindFlowReduceLabelData\",");
        w.Close(";");
        w.Line();
        w.Open("public static string String(this Kind kind)");
        w.Line("var idx = (int)kind;");
        w.Open("if (idx < 0 || idx >= s_names.Length)");
        w.Line("return \"Kind(\" + idx.ToString(CultureInfo.InvariantCulture) + \")\";");
        w.Close();
        w.Line("return s_names[idx];");
        w.Close();
        w.Close();
        w.Line();

        // Kind alias guards
        w.Open("public static partial class AstUtil");
        var skipGuards = new HashSet<string> { "IsJSDocKind" };
        var first = true;
        foreach (var g in s_api.KindGuards())
        {
            var funcName = char.ToUpperInvariant(g.GuardName[0]) + g.GuardName[1..];
            if (skipGuards.Contains(funcName)) continue;
            if (!first) w.Line();
            first = false;
            w.Line($"/// <summary>Kind alias {g.AliasName}.</summary>");
            if (g.IsRange)
            {
                w.Line($"public static bool {funcName}(Kind kind) => kind >= {KindConstName(g.First)} && kind <= {KindConstName(g.Last)};");
            }
            else
            {
                var expanded = s_api.ExpandKindAliasMembers(g.AliasName);
                w.Open($"public static bool {funcName}(Kind kind)");
                w.Open("switch (kind)");
                w.Line(CaseLabels(expanded.Select(KindConst)));
                w.Push();
                w.Line("return true;");
                w.Pop();
                w.Close();
                w.Line("return false;");
                w.Close();
            }
        }
        w.Close();
        return w.ToString();
    }

    // ────────────────────────────────────────────────────────────────────────
    // Bases.Generated.cs — one interface per Go base struct
    // ────────────────────────────────────────────────────────────────────────

    // Go methods declared on bases that C# expresses as interface members (for the private fields).
    private static readonly Dictionary<string, string[]> s_baseInterfaceMethods = new()
    {
        ["ModifiersBase"] = ["ModifierList Modifiers();"],
        ["ClassLikeBase"] = ["Node Name();"],
        ["NamedMemberBase"] = ["Node Name();"],
    };

    private static string GenerateBases()
    {
        var w = new CodeWriter();
        FileStart(w, "ast_generated.go (base struct definitions)");
        w.Line("// Go embeds base structs into each node struct. C# has single inheritance, so every Go base becomes an");
        w.Line("// interface (same name, same extends) whose members are the base's exported fields; every concrete node");
        w.Line("// class stores the fields itself and implements the interfaces. `&node.SomeBase` in Go is `node` in C#.");
        w.Line("// Private Go fields (modifiers, name, text) are internal fields on the classes, reachable through");
        w.Line("// the Go accessor methods (Modifiers(), Name()). NodeBase (Go: Node header + NodeDefault) is Node itself.");
        w.Line();
        w.Line("/// <summary>Go: <c>type NodeBase struct { NodeDefault }</c> (the Node header). Every node implements it via Node;");
        w.Line("/// every other base interface derives from it, so <c>AsNode()</c> is never ambiguous.</summary>");
        w.Open("public interface NodeBase");
        w.Line("Node AsNode();");
        w.Close();
        foreach (var b in s_api.BasesList())
        {
            if (b.Key == "NodeBase") continue;
            w.Line();
            var exts = b.ExtendsKeys.Where(k => k != "NodeBase").ToList();
            if (exts.Count == 0) exts.Add("NodeBase");
            var brand = b.Brand != null ? $" Brand: {b.Brand}." : "";
            w.Line($"/// <summary>Go: <c>type {b.Key} struct</c>.{brand}</summary>");
            w.Open($"public interface {b.Key} : {string.Join(", ", exts)}");
            foreach (var f in b.Fields)
            {
                if (f.NoGo || f.Private || char.IsLower(f.Name[0])) continue;
                var type = f.GoOnly ? GoOnlyCsType(f.RawType[0]) : CsType(f.Type);
                w.Line($"{type} {f.Name} {{ get; set; }}{(f.Optional ? " // Optional" : "")}");
            }
            if (s_baseInterfaceMethods.TryGetValue(b.Key, out var methods))
            {
                foreach (var m in methods) w.Line(m);
            }
            w.Close();
        }
        return w.ToString();
    }

    // ────────────────────────────────────────────────────────────────────────
    // Nodes.Generated.cs — node classes
    // ────────────────────────────────────────────────────────────────────────

    private static string GenerateNodes()
    {
        var w = new CodeWriter();
        FileStart(w, "ast_generated.go (node structs, ForEachChild, VisitEachChild, Clone, Name, subtree facts)",
            "System", "SF = TsSharp.Ast.SubtreeFacts");
        var resolution = new List<(string Node, string Compute, string Propagate)>();
        foreach (var node in s_api.Nodes())
        {
            Section(w, node.Name);
            GenerateNodeClass(w, node, resolution);
            w.Line();
        }

        Section(w, "Go method resolution of computeSubtreeFacts / propagateSubtreeFacts");
        w.Line("/// <summary>For each node: the Go type whose computeSubtreeFacts / propagateSubtreeFacts is selected (tests check that");
        w.Line("/// the hand-written ones exist in C#).</summary>");
        w.Open("internal static class SubtreeFactsResolution");
        w.Open("internal static readonly (string Node, string Compute, string Propagate)[] Table =");
        foreach (var (n, c, p) in resolution) w.Line($"(\"{n}\", \"{c}\", \"{p}\"),");
        w.Close(";");
        w.Close();
        return w.ToString();
    }

    private static string NewIfHides(string name) => s_nodeMemberNames.Contains(name) ? "new " : "";

    private static void GenerateNodeClass(CodeWriter w, NodeType node, List<(string, string, string)> resolution)
    {
        foreach (var m in node.Members)
        {
            if (m.Name == node.Name) throw new InvalidOperationException($"member {node.Name}.{m.Name} has the name of its class");
            if (m.Name == "Name") throw new InvalidOperationException($"unexpected public Name member on {node.Name}");
        }
        var storage = StorageOf(node);
        var interfaces = node.ExtendsKeys.Where(k => k != "NodeBase").ToList();
        var isComposite = TransitiveBaseKeys(node).Contains("CompositeBase");

        var kinds = node.AllKinds().Select(KindConst).ToList();
        w.Line($"/// <summary>Go: <c>{node.Name}</c>. Kinds: {string.Join(", ", kinds)}.{(node.HandWritten ? " Own members are hand-written (Ast/*.cs)." : "")}</summary>");
        w.Open($"public sealed partial class {node.Name} : Node{(interfaces.Count > 0 ? ", " + string.Join(", ", interfaces) : "")}");

        string? lastOrigin = null;
        foreach (var f in storage)
        {
            if (f.Origin != lastOrigin)
            {
                if (lastOrigin != null) w.Line();
                w.Line("// " + (f.Origin == node.Name ? "own members" : f.Origin));
                lastOrigin = f.Origin;
            }
            var comment = f.Optional ? " // Optional" : "";
            if (f.IsPrivate) w.Line($"internal {f.CsType} {f.Name};{comment}");
            else if (f.Name == "TokenFlags" && !isComposite) w.Line("public TokenFlags TokenFlags { get => (TokenFlags)facts; set => facts = (uint)value; } // see Node.facts");
            else w.Line($"public {NewIfHides(f.Name)}{f.CsType} {f.Name} {{ get; set; }}{comment}");
        }

        if (storage.Any(f => f.Name == "modifiers"))
        {
            w.Line();
            w.Line("public new ModifierList Modifiers() => modifiers;");
            w.Line();
            w.Line("internal void setModifiers(ModifierList modifiers) => this.modifiers = modifiers;");
        }
        if (storage.Any(f => f.Name == "name"))
        {
            w.Line();
            w.Line("public new Node Name() => name;");
        }

        if (!node.HandWritten)
        {
            GenerateForEachChild(w, node);
            GenerateVisitEachChild(w, node);
            GenerateClone(w, node);
        }

        // Subtree facts
        if (isComposite)
        {
            w.Line();
            w.Line("public override SF SubtreeFacts() => AstBases.subtreeFactsWorker(ref facts, this);");
        }
        var compute = ResolveMethod(node, "computeSubtreeFacts");
        var propagate = ResolveMethod(node, "propagateSubtreeFacts");
        resolution.Add((node.Name, compute, propagate));
        if (compute == node.Name && node.GenerateSubtreeFacts && !node.HandWritten)
        {
            GenerateSubtreeFacts(w, node);
        }
        EmitResolvedBaseMethod(w, node, "computeSubtreeFacts", compute);
        EmitResolvedBaseMethod(w, node, "propagateSubtreeFacts", propagate);

        w.Close();
    }

    private static void EmitResolvedBaseMethod(CodeWriter w, NodeType node, string method, string resolved)
    {
        if (resolved == node.Name || resolved == "NodeDefault") return; // own (generated or hand-written) or Node's default
        if (resolved == "Node") throw new InvalidOperationException($"{node.Name}.{method} resolves to the *Node dispatcher");
        w.Line();
        w.Line($"internal override SF {method}() => AstBases.{resolved}_{method}(this);");
    }

    private static string ForEachChildPart(MemberInfo m, bool generic)
    {
        var v = generic ? "ref v" : "v";
        return m.ListKind switch
        {
            "raw" => $"AstUtil.visitNodes({v}, {m.Name})",
            "ModifierList" => $"AstUtil.visitModifiers({v}, {m.Name})",
            "NodeList" => $"AstUtil.visitNodeList({v}, {m.Name})",
            _ => $"AstUtil.visit({v}, {m.Name})",
        };
    }

    private static void GenerateForEachChild(CodeWriter w, NodeType node)
    {
        var childMembers = SchemaMembers(node).Where(m => m.IsChild()).ToList();
        if (childMembers.Count == 0) return;
        foreach (var generic in (bool[])[false, true])
        {
            w.Line();
            w.Line(generic
                ? $"public new bool ForEachChild<TVisitor>(ref TVisitor v) {VisitorConstraint}"
                : "public new bool ForEachChild(Visitor v)");
            w.Line("{");
            w.Push();
            if (node.HandWrittenVisitor)
            {
                w.Line($"return AstUtil.forEachChild_{node.Name}(this, {(generic ? "ref v" : "v")});");
            }
            else
            {
                var parts = childMembers.Select(m => ForEachChildPart(m, generic)).ToList();
                if (parts.Count <= 3)
                {
                    w.Line($"return {string.Join(" || ", parts)};");
                }
                else
                {
                    w.Line($"return {parts[0]} ||");
                    for (var i = 1; i < parts.Count - 1; i++) w.Line($"    {parts[i]} ||");
                    w.Line($"    {parts[^1]};");
                }
            }
            w.Pop();
            w.Line("}");
        }
    }

    private static void GenerateVisitEachChild(CodeWriter w, NodeType node)
    {
        var members = SchemaMembers(node);
        if (!members.Any(m => m.IsChild())) return;
        w.Line();
        w.Open("public new Node VisitEachChild(NodeVisitor v)");
        if (node.HandWrittenVisitor)
        {
            w.Line($"return AstUtil.visitEachChild_{node.Name}(this, v);");
            w.Close();
            return;
        }
        var updateMembers = members.Where(m => !m.IsKindParam()).ToList();
        var rawLocals = new Dictionary<string, string>();
        foreach (var m in updateMembers)
        {
            if (m.IsChild() && m.Type is ListType { ListKind: "raw" })
            {
                var local = ParamName(m);
                rawLocals[m.Name] = local;
                w.Line($"// core.SameMap(node.{m.Name}, func(n *Node) *Node {{ return requiredChild(n, v.visitNode(n)) }})");
                w.Line($"var {local} = AstUtil.sameMapRequiredVisitNode({m.Name}, v);");
            }
        }
        var args = updateMembers.Select(m =>
        {
            if (!m.IsChild()) return m.Name;
            if (rawLocals.TryGetValue(m.Name, out var local)) return local;
            var visit = m.Visit != null ? "visit" + s_api.Capitalize(m.Visit)
                : m.ListKind == "ModifierList" ? "visitModifiers"
                : m.ListKind == "NodeList" ? "visitNodes"
                : m.Type is PrimitiveType { Name: "Token" } ? "visitToken"
                : "visitNode";
            var result = $"v.{visit}({m.Name})";
            return m.Optional ? result : $"AstUtil.requiredChild({m.Name}, {result})";
        });
        w.Line($"return v.Factory.Update{node.Name}(this{string.Concat(args.Select(a => ", " + a))});");
        w.Close();
    }

    private static void GenerateClone(CodeWriter w, NodeType node)
    {
        var members = SchemaMembers(node);
        var args = string.Join(", ", members.Select(m =>
        {
            if (m.IsKindParam()) return "Kind";
            if (m.Inherited && m.DeclaredType is AliasType { Name: "ModifierLike" }) return "Modifiers()";
            return m.Name;
        }));
        w.Line();
        w.Open("public new Node Clone(NodeFactoryCoercible f)");
        if (node.KindAliases.Count > 0)
        {
            w.Open("switch (Kind)");
            w.Line($"case {KindConstName(node.SyntaxKindName)}:");
            w.Push();
            w.Line($"return AstUtil.cloneNode(f.AsNodeFactory().New{node.Name}({args}), this, f.AsNodeFactory().hooks);");
            w.Pop();
            foreach (var alias in node.KindAliases)
            {
                w.Line($"case {KindConstName(alias)}:");
                w.Push();
                w.Line($"return AstUtil.cloneNode(f.AsNodeFactory().New{alias}({args}), this, f.AsNodeFactory().hooks);");
                w.Pop();
            }
            w.Line("default:");
            w.Push();
            w.Line($"throw new InvalidOperationException(\"unexpected kind in {node.Name}.Clone: \" + Kind.String());");
            w.Pop();
            w.Close();
        }
        else
        {
            w.Line($"return AstUtil.cloneNode(f.AsNodeFactory().New{node.Name}({args}), this, f.AsNodeFactory().hooks);");
        }
        w.Close();
    }

    private static string SubtreeFactsTerm(MemberInfo m)
    {
        if (m.ListKind == "ModifierList") return $"AstUtil.propagateModifierListSubtreeFacts({m.Name})";
        if (m.Type is ListType) return $"AstUtil.propagateNodeListSubtreeFacts({m.Name}, AstUtil.propagateSubtreeFacts)";
        return $"AstUtil.propagateSubtreeFacts({m.Name})";
    }

    private static void GenerateSubtreeFacts(CodeWriter w, NodeType node)
    {
        var childMembers = SchemaMembers(node).Where(m => m.IsChild()).ToList();
        w.Line();
        w.Open("internal override SF computeSubtreeFacts()");
        if (childMembers.Count == 0)
        {
            w.Line("return SF.None;");
        }
        else
        {
            for (var i = 0; i < childMembers.Count; i++)
            {
                var term = SubtreeFactsTerm(childMembers[i]);
                var suffix = i < childMembers.Count - 1 ? " |" : ";";
                w.Line(i == 0 ? $"return {term}{suffix}" : $"    {term}{suffix}");
            }
        }
        w.Close();
    }

    // ────────────────────────────────────────────────────────────────────────
    // NodeFactory.Generated.cs — New* / Update*
    // ────────────────────────────────────────────────────────────────────────

    private static bool IsNodeFlagsMember(MemberInfo m) => m.Type is PrimitiveType { Name: "NodeFlags" };

    private static string GenerateFactory()
    {
        var w = new CodeWriter();
        FileStart(w, "ast_generated.go (NodeFactory New*/Update* methods)", "System");
        w.Line("// Go allocates some node kinds from per-factory arenas (core.Arena); in C# every node is a plain `new` (Gen0");
        w.Line("// bump allocation), so the arena fields of Go's NodeFactory have no counterpart.");
        w.Open("public sealed partial class NodeFactory");
        var first = true;
        foreach (var node in s_api.Nodes())
        {
            if (node.HandWritten) continue;
            if (!first) w.Line();
            first = false;
            w.Line($"// {node.Name}");
            w.Line();
            GenerateNewFactory(w, node);
            GenerateUpdateFactory(w, node);
        }
        w.Close();
        return w.ToString();
    }

    private static void EmitNewFactory(CodeWriter w, string funcName, string kindName, NodeType node, List<MemberInfo> members,
        MemberInfo? kindMember, List<MemberInfo> nodeFlagsMembers)
    {
        var parameters = string.Join(", ", members.Select(m => $"{CsType(m.Type)} {ParamName(m)}"));
        w.Open($"public Node {funcName}({parameters})");
        if (kindMember != null) WriteKindCheck(w, node, ParamName(kindMember), $"Invalid node kind for {node.Name}");
        if (node.Name == "ArrowFunction")
        {
            w.Open("if (equalsGreaterThanToken == null)");
            w.Line("equalsGreaterThanToken = NewToken(Kind.EqualsGreaterThanToken);");
            w.Close();
        }
        w.Line($"var data = new {node.Name}();");
        foreach (var m in members)
        {
            if (m.IsKindParam() || IsNodeFlagsMember(m)) continue;
            var value = m.Bitmask != null ? $"{ParamName(m)} & {BitmaskCs(m.Bitmask)}" : ParamName(m);
            w.Line($"data.{m.Name} = {value};");
        }
        if (HasTextContent(node)) w.Line("textCount++;");
        var kindArg = kindMember != null ? ParamName(kindMember) : KindConstName(kindName);
        if (nodeFlagsMembers.Count > 0)
        {
            w.Line($"var node = newNode({kindArg}, data);");
            foreach (var m in nodeFlagsMembers)
            {
                w.Line(m.Bitmask != null ? $"node.Flags |= {ParamName(m)} & {BitmaskCs(m.Bitmask)};" : $"node.Flags = {ParamName(m)};");
            }
            w.Line("return node;");
        }
        else
        {
            w.Line($"return newNode({kindArg}, data);");
        }
        w.Close();
    }

    private static void GenerateNewFactory(CodeWriter w, NodeType node)
    {
        var members = SchemaMembers(node);
        var kindMember = members.FirstOrDefault(m => m.IsKindParam());
        var nodeFlagsMembers = members.Where(IsNodeFlagsMember).ToList();
        if (node.Name == "Token")
        {
            var tokenKinds = new HashSet<string>(node.AllKinds().Select(KindConst));
            w.Open("public Node NewToken(Kind kind)");
            w.Open("if (!AstUtil.IsTokenKind(kind))");
            w.Line("throw new InvalidOperationException(\"Invalid token kind\");");
            w.Close();
            w.Open("switch (kind)");
            foreach (var (canonicalNode, kinds) in CanonicalNodesByKind())
            {
                if (canonicalNode == node) continue;
                var overlapping = kinds.Where(tokenKinds.Contains).ToList();
                if (overlapping.Count == 0) continue;
                w.Line(CaseLabels(overlapping));
                w.Push();
                w.Line($"return newNode(kind, new {canonicalNode.Name}());");
                w.Pop();
            }
            w.Line("default:");
            w.Push();
            w.Line("return newNode(kind, new Token());");
            w.Pop();
            w.Close();
            w.Close();
        }
        else
        {
            EmitNewFactory(w, "New" + node.Name, node.SyntaxKindName, node, members, kindMember, nodeFlagsMembers);
        }
        foreach (var alias in node.KindAliases)
        {
            w.Line();
            EmitNewFactory(w, "New" + alias, alias, node, members, kindMember, nodeFlagsMembers);
        }
    }

    private static void GenerateUpdateFactory(CodeWriter w, NodeType node)
    {
        var members = SchemaMembers(node);
        var updateMembers = members.Where(m => !m.IsKindParam()).ToList();
        if (updateMembers.Count == 0) return;
        if (!updateMembers.Any(m => m.IsChild())) return;

        var parameters = string.Join("", updateMembers.Select(m => $", {CsType(m.Type)} {ParamName(m)}"));
        w.Line();
        w.Open($"public Node Update{node.Name}({node.Name} node{parameters})");
        var comparisons = updateMembers.Select(m =>
            m.Type is ListType { ListKind: "raw" }
                ? $"!AstUtil.sameSlice({ParamName(m)}, node.{m.Name})"
                : m.Type is PrimitiveType { Name: "any" }
                    ? $"!ReferenceEquals({ParamName(m)}, node.{m.Name})"
                    : $"{ParamName(m)} != node.{m.Name}");
        w.Open($"if ({string.Join(" || ", comparisons)})");
        var newArgs = string.Join(", ", members.Select(m => m.IsKindParam() ? "node.Kind" : ParamName(m)));
        if (node.KindAliases.Count > 0)
        {
            w.Open("switch (node.Kind)");
            w.Line($"case {KindConstName(node.SyntaxKindName)}:");
            w.Push();
            w.Line($"return AstUtil.updateNode(New{node.Name}({newArgs}), node, hooks);");
            w.Pop();
            foreach (var alias in node.KindAliases)
            {
                w.Line($"case {KindConstName(alias)}:");
                w.Push();
                w.Line($"return AstUtil.updateNode(New{alias}({newArgs}), node, hooks);");
                w.Pop();
            }
            w.Line("default:");
            w.Push();
            w.Line($"throw new InvalidOperationException(\"unexpected kind in Update{node.Name}: \" + node.Kind.String());");
            w.Pop();
            w.Close();
        }
        else
        {
            w.Line($"return AstUtil.updateNode(New{node.Name}({newArgs}), node, hooks);");
        }
        w.Close();
        w.Line("return node;");
        w.Close();
    }

    // ────────────────────────────────────────────────────────────────────────
    // Node.Generated.cs — dispatch on Kind, As*(), Is*()
    // ────────────────────────────────────────────────────────────────────────

    private static string GenerateNodeDispatch()
    {
        var w = new CodeWriter();
        FileStart(w, "ast_generated.go (Kind dispatch, accessors, As*/Is*)", "System", "System.Runtime.CompilerServices");
        w.Line("// Dispatch switches on Kind (a jump table) and reinterprets `this` with Unsafe.As: the factory is the only");
        w.Line("// writer of Kind, and it always allocates the class that owns that kind (Go's \"SAFETY\" invariant).");
        w.Open("public abstract partial class Node");

        // ForEachChild dispatch
        Section(w, "ForEachChild dispatch");
        foreach (var generic in (bool[])[false, true])
        {
            w.Line(generic
                ? $"public bool ForEachChild<TVisitor>(ref TVisitor v) {VisitorConstraint}"
                : "public bool ForEachChild(Visitor v)");
            w.Line("{");
            w.Push();
            w.Open("switch (Kind)");
            foreach (var node in s_api.Nodes())
            {
                if (!HasForEachChild(node)) continue;
                var kinds = node.AllKinds().Select(KindConst).ToList();
                if (kinds.Count == 0) continue;
                w.Line(CaseLabels(kinds));
                w.Push();
                w.Line($"return Unsafe.As<{node.Name}>(this).ForEachChild({(generic ? "ref v" : "v")});");
                w.Pop();
            }
            w.Line("default:");
            w.Push();
            w.Line("return false;");
            w.Pop();
            w.Close();
            w.Pop();
            w.Line("}");
            w.Line();
        }

        Section(w, "VisitEachChild dispatch");
        w.Open("public Node VisitEachChild(NodeVisitor v)");
        w.Open("switch (Kind)");
        foreach (var node in s_api.Nodes())
        {
            if (!HasForEachChild(node)) continue;
            var kinds = node.AllKinds().Select(KindConst).ToList();
            if (kinds.Count == 0) continue;
            w.Line(CaseLabels(kinds));
            w.Push();
            w.Line($"return Unsafe.As<{node.Name}>(this).VisitEachChild(v);");
            w.Pop();
        }
        w.Line("default:");
        w.Push();
        w.Line("return this;");
        w.Pop();
        w.Close();
        w.Close();
        w.Line();

        Section(w, "Clone dispatch");
        w.Open("public Node Clone(NodeFactoryCoercible f)");
        w.Open("switch (Kind)");
        w.Line("case Kind.kindFlowSwitchClauseData: case Kind.kindFlowReduceLabelData:");
        w.Push();
        w.Line("return null;");
        w.Pop();
        foreach (var (node, kinds) in CanonicalNodesByKind())
        {
            w.Line(CaseLabels(kinds));
            w.Push();
            w.Line($"return Unsafe.As<{node.Name}>(this).Clone(f);");
            w.Pop();
        }
        w.Line("default:");
        w.Push();
        w.Line("return null;");
        w.Pop();
        w.Close();
        w.Close();
        w.Line();

        // Data accessors: one bit table indexed by Kind.
        Section(w, "Node accessor dispatch (compact kind-indexed table)");
        var bits = new int[KindTableLength];
        for (var i = 0; i < s_nodeAccessors.Length; i++)
        {
            foreach (var node in s_api.Nodes())
            {
                if (!TransitiveBaseKeys(node).Contains(s_nodeAccessors[i].Base)) continue;
                foreach (var k in node.AllKinds()) bits[KindValueOf(KindConst(k))] |= 1 << i;
            }
        }
        for (var i = 0; i < s_nodeAccessors.Length; i++) w.Line($"private const ushort {s_nodeAccessors[i].Method}Bit = 1 << {i};");
        w.Line();
        w.Line("/// <summary>Per Kind: which Go base data accessors apply (bit i = s_nodeAccessors[i]).</summary>");
        w.Line("private static ReadOnlySpan<ushort> s_nodeDataBits =>");
        w.Line("[");
        w.Push();
        WriteTable(w, bits.Select(b => b.ToString(CultureInfo.InvariantCulture)).ToList());
        w.Pop();
        w.Line("];");
        foreach (var (method, b) in s_nodeAccessors)
        {
            w.Line();
            w.Line($"public {b} {method}() => (s_nodeDataBits[(int)Kind] & {method}Bit) != 0 ? Unsafe.As<{b}>(this) : null;");
        }
        w.Line();

        Section(w, "Common node accessor dispatch");
        GenerateIndexedDispatch(w, "Name", "Node", node => HasMember(node, "name"), "name");
        GenerateIndexedDispatch(w, "Modifiers", "ModifierList", node => HasMember(node, "modifiers"), "modifiers");

        Section(w, "As*() cast methods");
        var firstAs = true;
        foreach (var node in s_api.Nodes())
        {
            if (!firstAs) w.Line();
            firstAs = false;
            w.Open($"public {node.Name} As{node.Name}()");
            WriteKindCheck(w, node, "Kind", $"Invalid node cast to {node.Name}");
            w.Line($"return Unsafe.As<{node.Name}>(this);");
            w.Close();
        }
        w.Close();
        w.Line();

        // SetModifiers
        w.Open("public readonly partial struct MutableNode");
        w.Open("public void SetModifiers(ModifierList modifiers)");
        w.Open("switch (n.Kind)");
        foreach (var node in s_api.Nodes())
        {
            if (!HasMember(node, "modifiers")) continue;
            var kinds = node.AllKinds().Select(KindConst).ToList();
            if (kinds.Count == 0) continue;
            w.Line(CaseLabels(kinds));
            w.Push();
            w.Line($"Unsafe.As<{node.Name}>(n).setModifiers(modifiers);");
            w.Line("break;");
            w.Pop();
        }
        w.Close();
        w.Close();
        w.Close();
        w.Line();

        // Is*()
        w.Open("public static partial class AstUtil");
        var firstIs = true;
        foreach (var node in s_api.Nodes())
        {
            foreach (var (name, body) in IsFunctions(node))
            {
                if (!firstIs) w.Line();
                firstIs = false;
                if (body.Count == 1)
                {
                    w.Line($"public static bool {name}(Node node) => {body[0]};");
                }
                else
                {
                    w.Open($"public static bool {name}(Node node)");
                    foreach (var line in body) w.Line(line);
                    w.Close();
                }
            }
        }
        w.Close();
        return w.ToString();
    }

    private static IEnumerable<(string Name, List<string> Body)> IsFunctions(NodeType node)
    {
        var kindTypes = node.KindTypes();
        if (node.KindTypeOf is TypeParameterType)
        {
            yield return ("Is" + node.Name,
            [
                "switch (node.Kind)",
                "{",
                "    " + CaseLabels(kindTypes.Select(KindConst)),
                "        return true;",
                "}",
                "return false;",
            ]);
            yield break;
        }
        if (node.IsMultiKind())
        {
            foreach (var k in kindTypes) yield return ("Is" + k.Name, [$"node.Kind == {KindConst(k)}"]);
            yield break;
        }
        yield return ("Is" + node.Name, [$"node.Kind == {KindConstName(node.SyntaxKindName)}"]);
        foreach (var alias in node.KindAliases) yield return ("Is" + alias, [$"node.Kind == {KindConstName(alias)}"]);
    }

    private static void GenerateIndexedDispatch(CodeWriter w, string method, string ret, Func<NodeType, bool> has, string field)
    {
        var cases = new List<(NodeType Node, List<string> Kinds)>();
        foreach (var node in s_api.Nodes())
        {
            if (!has(node)) continue;
            var kinds = node.AllKinds().Select(KindConst).ToList();
            if (kinds.Count != 0) cases.Add((node, kinds));
        }
        if (cases.Count > 255) throw new InvalidOperationException($"{method} dispatch exceeds the byte index range");
        var table = new int[KindTableLength];
        for (var i = 0; i < cases.Count; i++)
        {
            foreach (var k in cases[i].Kinds) table[KindValueOf(k)] = i + 1;
        }
        w.Line("// Dense indices give a jump table; zero is reserved for kinds without the accessor.");
        w.Line($"private static ReadOnlySpan<byte> s_node{method}Dispatch =>");
        w.Line("[");
        w.Push();
        WriteTable(w, table.Select(b => b.ToString(CultureInfo.InvariantCulture)).ToList());
        w.Pop();
        w.Line("];");
        w.Line();
        w.Open($"public {ret} {method}()");
        w.Open($"switch (s_node{method}Dispatch[(int)Kind])");
        for (var i = 0; i < cases.Count; i++)
        {
            w.Line($"case {i + 1}: return Unsafe.As<{cases[i].Node.Name}>(this).{field};");
        }
        w.Line("default: return null;");
        w.Close();
        w.Close();
        w.Line();
    }

    private static void WriteTable(CodeWriter w, List<string> values)
    {
        const int perLine = 16;
        for (var i = 0; i < values.Count; i += perLine)
        {
            var chunk = values.Skip(i).Take(perLine);
            w.Line(string.Join(", ", chunk) + "," + $" // {i}..{Math.Min(i + perLine, values.Count) - 1}");
        }
    }
}
