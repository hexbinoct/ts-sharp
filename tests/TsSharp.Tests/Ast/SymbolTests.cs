// Ported from TypeScript v7.1.2: tsc/internal/ast/symbol_test.go
// (TestSymbolFieldsArePrivate/TestSymbolHotRecordLayout/TestSymbolNilExtraFieldsDoNotAllocate check Go struct layout
// and escape analysis; their C# analogues are below where meaningful.) Plus SymbolTable behaviour tests.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TsSharp.Ast;
using Xunit;

namespace TsSharp.Tests.Ast;

public class SymbolTests
{
    [Fact]
    public void SymbolFieldsArePrivate()
    {
        foreach (var field in typeof(Symbol).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            Assert.False(field.IsPublic, $"Symbol field {field.Name} must not be public");
        }
    }

    [Fact]
    public void SymbolAccessors()
    {
        var arena = new SymbolExtraArena();
        var symbol = AstUtil.NewSymbol();
        Assert.Equal(SymbolFlags.None, symbol.Flags());
        Assert.Equal((CheckFlags)0, symbol.CheckFlags());
        Assert.Equal("", symbol.Name());
        Assert.Null(symbol.Declarations());
        Assert.Null(symbol.ValueDeclaration());
        Assert.Null(symbol.Members());
        Assert.Null(symbol.Exports());
        Assert.Null(symbol.Parent());
        Assert.Null(symbol.ExportSymbol());

        var factory = new NodeFactory();
        var declaration = factory.NewIdentifier("d");
        var otherDeclaration = factory.NewIdentifier("o");
        var member = AstUtil.NewSymbol();
        var export = AstUtil.NewSymbol();
        var parent = AstUtil.NewSymbol();
        var exportSymbol = AstUtil.NewSymbol();
        Node[] declarations = [declaration];
        var members = AstUtil.SymbolTableOf("member", member);
        var exports = AstUtil.SymbolTableOf("export", export);

        symbol.SetFlags(SymbolFlags.Class | SymbolFlags.Transient);
        symbol.SetCheckFlags(CheckFlags.Readonly);
        symbol.SetName("C");
        symbol.SetDeclarations(declarations);
        symbol.SetValueDeclaration(declaration);
        symbol.SetMembers(members, arena);
        symbol.SetExports(exports, arena);
        symbol.SetParent(parent);
        symbol.SetExportSymbol(exportSymbol, arena);

        Assert.Equal(SymbolFlags.Class | SymbolFlags.Transient, symbol.Flags());
        Assert.Equal(CheckFlags.Readonly, symbol.CheckFlags());
        Assert.Equal("C", symbol.Name());
        Assert.Same(declaration, symbol.Declarations()[0]);
        Assert.Same(declaration, symbol.ValueDeclaration());
        Assert.Same(member, symbol.Members().Get("member"));
        Assert.Same(export, symbol.Exports().Get("export"));
        Assert.Same(parent, symbol.Parent());
        Assert.Same(exportSymbol, symbol.ExportSymbol());

        declarations[0] = otherDeclaration;
        Assert.Same(otherDeclaration, symbol.Declarations()[0]);
        symbol.Declarations()[0] = declaration;
        Assert.Same(declaration, declarations[0]);
        symbol.Members().Set("added", export);
        Assert.Same(export, members.Get("added"));
        symbol.Exports().Set("added", member);
        Assert.Same(member, exports.Get("added"));

        symbol.SetFlags(SymbolFlags.None);
        symbol.SetCheckFlags(0);
        symbol.SetName("");
        symbol.SetDeclarations(null);
        symbol.SetValueDeclaration(null);
        symbol.SetMembers(null, arena);
        symbol.SetExports(null, arena);
        symbol.SetParent(null);
        symbol.SetExportSymbol(null, arena);

        Assert.Equal(SymbolFlags.None, symbol.Flags());
        Assert.Equal("", symbol.Name());
        Assert.Null(symbol.Declarations());
        Assert.Null(symbol.ValueDeclaration());
        Assert.Null(symbol.Members());
        Assert.Null(symbol.Exports());
        Assert.Null(symbol.Parent());
        Assert.Null(symbol.ExportSymbol());
    }

    [Fact]
    public void SymbolTableInitialization()
    {
        var arena = new SymbolExtraArena();
        var symbol = AstUtil.NewSymbol();
        var member = AstUtil.NewSymbol();
        var export = AstUtil.NewSymbol();

        var members = AstUtil.GetMembers(symbol, arena);
        members.Set("member", member);
        Assert.Same(member, symbol.Members().Get("member"));
        Assert.Same(member, AstUtil.GetMembers(symbol, arena).Get("member"));

        var exports = AstUtil.GetExports(symbol, arena);
        exports.Set("export", export);
        Assert.Same(export, symbol.Exports().Get("export"));
        Assert.Same(export, AstUtil.GetExports(symbol, arena).Get("export"));

        symbol.SetMembers(null, arena);
        symbol.SetExports(null, arena);
        Assert.NotNull(AstUtil.GetMembers(symbol, arena));
        Assert.NotNull(AstUtil.GetExports(symbol, arena));
        Assert.Equal(0, symbol.Members().Len());
        Assert.Equal(0, symbol.Exports().Len());
    }

    [Fact]
    public void SymbolNilExtraFieldsDoNotAllocate()
    {
        var arena = new SymbolExtraArena();
        var symbol = AstUtil.NewSymbol();
        symbol.SetMembers(null, arena);
        symbol.SetExports(null, arena);
        symbol.SetExportSymbol(null, arena);
        var data = typeof(Symbol).GetField("data", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(symbol)!;
        Assert.Null(data.GetType().GetField("extra", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(data));
    }

    [Fact]
    public void SymbolSharedExtraData()
    {
        var arena = new SymbolExtraArena();
        var otherArena = new SymbolExtraArena();
        var symbol = AstUtil.NewSymbol();
        var alias = AstUtil.NewSymbol();
        alias.SetSymbolData(symbol);
        var member = AstUtil.NewSymbol();
        var export = AstUtil.NewSymbol();
        alias.SetMembers(AstUtil.SymbolTableOf("member", member), arena);
        symbol.SetExports(AstUtil.SymbolTableOf("export", export), otherArena);
        alias.SetExportSymbol(export, otherArena);
        Assert.Same(member, symbol.Members().Get("member"));
        Assert.Same(export, alias.Exports().Get("export"));
        Assert.Same(export, symbol.ExportSymbol());
        symbol.SetMembers(null, otherArena);
        alias.SetExports(null, arena);
        symbol.SetExportSymbol(null, arena);
        Assert.Null(alias.Members());
        Assert.Null(symbol.Exports());
        Assert.Null(alias.ExportSymbol());
        AstUtil.GetMembers(alias, otherArena).Set("new", export);
        AstUtil.GetExports(symbol, arena).Set("new", member);
        Assert.Same(export, symbol.Members().Get("new"));
        Assert.Same(member, alias.Exports().Get("new"));
    }

    private static Symbol Named(string name)
    {
        var s = AstUtil.NewSymbol();
        s.SetName(name);
        return s;
    }

    // The table is searched directly up to 4 entries, by tags up to 16, and by an index above that. Random operations around
    // these borders have the same result as on a plain list. The names collide often: some have the same tag.
    [Theory]
    [InlineData(4)]
    [InlineData(7)]
    [InlineData(17)]
    [InlineData(40)]
    public void SymbolTableEqualsList(int size)
    {
        var random = new Random(size);
        var names = Enumerable.Range(0, size * 2).Select(i => i == 0 ? "" : (i % 3) switch { 0 => $"a{i}b", 1 => $"name{i}", _ => new string('x', i) }).ToArray();
        var table = AstUtil.NewSymbolTable();
        var list = new List<(string name, Symbol symbol)>();
        for (var step = 0; step < 4000; step++)
        {
            var name = names[random.Next(names.Length)];
            var symbol = AstUtil.NewSymbol();
            symbol.SetName(random.Next(8) == 0 ? "other name" : name); // makes a proxy
            var position = list.FindIndex(e => e.name == name);
            switch (random.Next(list.Count > size ? 3 : 8))
            {
                case 0 or 1 when step % 500 != 0:
                    table.Delete(name);
                    if (position >= 0)
                    {
                        list.RemoveAt(position);
                    }
                    break;
                case 2 when position >= 0:
                    table.Set(name, symbol);
                    list[position] = (name, symbol);
                    break;
                case 3:
                    table = table.Clone();
                    break;
                case 4 when step % 50 == 0:
                    table.ClearTable();
                    list.Clear();
                    break;
                default:
                    Assert.Equal(position < 0, table.AddIfAbsent(new string(name.AsSpan()), symbol));
                    if (position < 0)
                    {
                        list.Add((name, symbol));
                    }
                    break;
            }
            Assert.Equal(list.Count, table.Count);
            for (var i = 0; i < list.Count; i++)
            {
                Assert.Equal(list[i].name, table.KeyAt(i));
                Assert.Same(list[i].symbol, table.SymbolAt(i));
            }
            foreach (var n in names)
            {
                Assert.Equal(list.FindIndex(e => e.name == n), table.Find(new string(n.AsSpan())));
            }
        }
    }

    [Fact]
    public void NullSymbolTableIsReadable()
    {
        SymbolTable table = null!;
        Assert.Equal(0, table.Len());
        Assert.Equal(-1, table.Find("x"));
        Assert.Null(table.Get("x"));
        Assert.False(table.Lookup("x").ok);
        Assert.Null(table.Clone());
        foreach (var _ in table.All()) Assert.Fail("empty");
        table.Clear();
    }

    [Theory]
    [InlineData(3)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(100)]
    public void SymbolTableKeepsInsertionOrderAndIndexes(int count)
    {
        var table = AstUtil.NewSymbolTable();
        var symbols = new List<Symbol>();
        for (var i = 0; i < count; i++)
        {
            var s = Named("n" + i);
            symbols.Add(s);
            Assert.True(table.AddIfAbsent(s.Name(), s));
        }
        Assert.False(table.AddIfAbsent("n0", Named("n0")));
        Assert.Equal(count, table.Len());
        var i2 = 0;
        foreach (var (key, symbol) in table.All())
        {
            Assert.Equal("n" + i2, key);
            Assert.Same(symbols[i2], symbol);
            i2++;
        }
        for (var i = 0; i < count; i++) Assert.Same(symbols[i], table.Get("n" + i));
        Assert.Null(table.Get("missing"));

        // Set on an existing key replaces in place.
        var replacement = Named("n1");
        table.Set("n1", replacement);
        Assert.Equal(1, table.Find("n1"));
        Assert.Same(replacement, table.SymbolAt(1));

        // Delete keeps the order of the rest.
        table.Delete("n0");
        Assert.Equal(count - 1, table.Len());
        Assert.Equal("n1", table.KeyAt(0));
        Assert.Null(table.Get("n0"));
        for (var i = 2; i < count; i++) Assert.Same(symbols[i], table.Get("n" + i));

        var clone = table.Clone();
        Assert.Equal(table.Len(), clone.Len());
        Assert.Same(table.Get("n" + (count - 1)), clone.Get("n" + (count - 1)));
        table.Clear();
        Assert.Equal(0, table.Len());
        Assert.Null(table.Get("n1"));
    }

    [Fact]
    public void SymbolTableStoresNameProxies()
    {
        var table = AstUtil.NewSymbolTable();
        var symbol = Named("original");
        table.Set("alias", symbol);
        Assert.Equal("alias", table.KeyAt(0));
        Assert.Same(symbol, table.SymbolAt(0));
        Assert.Same(symbol, table.Get("alias"));
        Assert.Null(table.Get("original"));
    }

    [Fact]
    public void InternalSymbolNames()
    {
        Assert.Equal("__call", AstUtil.EscapeInternalSymbolName(AstUtil.InternalSymbolNameCall));
        Assert.Equal("__type", AstUtil.EscapeSymbolName(AstUtil.InternalSymbolNameType));
        Assert.Equal("___proto__", AstUtil.EscapeSymbolName("__proto__"));
        Assert.Equal("x", AstUtil.EscapeSymbolName("x"));
        Assert.Equal("a__b__c", AstUtil.EscapeAllInternalSymbolNames("a" + AstUtil.InternalSymbolNamePrefix + "b" + AstUtil.InternalSymbolNamePrefix + "c"));
        Assert.Equal(1, AstUtil.InternalSymbolNamePrefix.Length);
        Assert.True(AstUtil.IsAmbientModuleSymbolName("\"fs\""));
        Assert.Equal(("foo/", true), AstUtil.TryGetAmbientModuleNameFromSymbolName(AstUtil.InternalSymbolNamePrefix + "\"foo/\"pattern@1"));
        Assert.False(AstUtil.IsAmbientModuleSymbolName("fs"));
    }

    [Fact]
    public void SymbolIds()
    {
        var a = AstUtil.NewSymbol();
        var id = AstUtil.GetSymbolId(a);
        Assert.NotEqual(0UL, id);
        Assert.Equal(id, AstUtil.GetSymbolId(a));
        var generator = new SymbolIdGenerator();
        Assert.True(generator.GetSymbolId(AstUtil.NewSymbol()) >= AstUtil.BlockIdOffset);
    }

    // C#-only: the index stores hashes and is copied and grown without the keys; check it against a plain list.
    [Fact]
    public void SymbolTableMatchesAModel()
    {
        var random = new System.Random(1);
        for (int round = 0; round < 100; round++)
        {
            var table = AstUtil.NewSymbolTableWithCapacity(random.Next(2) == 0 ? 0 : random.Next(40));
            var model = new System.Collections.Generic.List<(string name, Symbol symbol)>();
            int names = random.Next(1, 200);
            for (int step = 0; step < 400; step++)
            {
                string name = "n" + random.Next(names);
                int at = model.FindIndex(e => e.name == name);
                var symbol = AstUtil.NewSymbol();
                symbol.SetName(random.Next(5) == 0 ? "other" : name);
                switch (random.Next(10))
                {
                    case 0:
                        table.Delete(name);
                        if (at >= 0)
                        {
                            model.RemoveAt(at);
                        }
                        break;
                    case 1:
                        table = table.Clone();
                        break;
                    case 2 or 3:
                        table.Set(name, symbol);
                        if (at >= 0)
                        {
                            model[at] = (name, symbol);
                        }
                        else
                        {
                            model.Add((name, symbol));
                        }
                        break;
                    default:
                        Assert.Equal(at < 0, table.TryAdd(name, symbol, out int position));
                        Assert.Equal(at < 0 ? model.Count : at, position);
                        if (at < 0)
                        {
                            model.Add((name, symbol));
                        }
                        break;
                }
                Assert.Equal(model.FindIndex(e => e.name == name), table.Find(name));
            }
            var entries = new System.Collections.Generic.List<(string, Symbol)>();
            foreach (var entry in table.All())
            {
                entries.Add(entry);
            }
            Assert.Equal(model, entries);
        }
    }
}
