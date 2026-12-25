// Ported from TypeScript v7.1.2: tsc/internal/ast/symbol.go
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using TsSharp.Core;

namespace TsSharp.Ast;

/// <summary>
/// Symbol stores flags, checkFlags, and id uniquely for every symbol instance, but may share symbolData with other
/// symbols. This is done so that instantiated symbols in the checker can all share the same underlying symbolData.
/// Every Symbol needs its data field initialized either through SymbolWithData.Initialize or by explicitly setting it
/// with Symbol.SetSymbolData.
/// </summary>
public class Symbol
{
    internal SymbolFlags flags;
    internal CheckFlags checkFlags; // Non-zero only in transient symbols created by Checker
    internal ulong id; // Go: atomic.Uint64
    internal SymbolWithData data; // Go: *symbolData

    public SymbolFlags Flags() => flags;

    public CheckFlags CheckFlags() => checkFlags;

    public string Name() => data.name;

    public Node[] Declarations() => data.declarations;

    public Node ValueDeclaration() => data.valueDeclaration;

    public Symbol Parent() => data.parent;

    public SymbolTable Members()
    {
        if (data.extra == null)
        {
            return null;
        }
        return data.extra.members;
    }

    public SymbolTable Exports()
    {
        if (data.extra == null)
        {
            return null;
        }
        return data.extra.exports;
    }

    public Symbol ExportSymbol()
    {
        if (data.extra == null)
        {
            return null;
        }
        return data.extra.exportSymbol;
    }

    public void SetFlags(SymbolFlags value) => flags = value;

    public void SetCheckFlags(CheckFlags value) => checkFlags = value;

    public void SetName(string value) => data.name = value;

    public void SetDeclarations(Node[] value) => data.declarations = value;

    public void SetValueDeclaration(Node value) => data.valueDeclaration = value;

    public void SetParent(Symbol value) => data.parent = value;

    internal symbolExtra ensureExtra(SymbolExtraArena arena)
    {
        if (data.extra == null)
        {
            data.extra = arena.New();
        }
        return data.extra;
    }

    public void SetMembers(SymbolTable value, SymbolExtraArena arena)
    {
        if (value != null || data.extra != null)
        {
            ensureExtra(arena).members = value;
        }
    }

    public void SetExports(SymbolTable value, SymbolExtraArena arena)
    {
        if (value != null || data.extra != null)
        {
            ensureExtra(arena).exports = value;
        }
    }

    public void SetExportSymbol(Symbol value, SymbolExtraArena arena)
    {
        if (value != null || data.extra != null)
        {
            ensureExtra(arena).exportSymbol = value;
        }
    }

    /// <summary>
    /// Initializes a Symbol's data field with the data from another Symbol. This allows multiple symbols to share the
    /// same underlying symbolData.
    /// </summary>
    public void SetSymbolData(Symbol other) => data = other.data;

    public bool IsExternalModule() => (Flags() & SymbolFlags.Module) != 0 && AstUtil.IsAmbientModuleSymbolName(Name());

    public bool IsStatic()
    {
        if (ValueDeclaration() == null)
        {
            return false;
        }
        var modifierFlags = ValueDeclaration().ModifierFlags();
        return (modifierFlags & ModifierFlags.Static) != 0;
    }

    /// <summary>See comment on `declareModuleMember` in `binder.go`.</summary>
    public SymbolFlags CombinedLocalAndExportSymbolFlags()
    {
        if (ExportSymbol() != null)
        {
            return Flags() | ExportSymbol().Flags();
        }
        return Flags();
    }
}

internal sealed class symbolExtra
{
    internal SymbolTable members;
    internal SymbolTable exports;
    internal Symbol exportSymbol;
}

/// <summary>
/// SymbolExtraArena batches optional symbol metadata without adding an allocator pointer to every symbol.
/// PERF: Go allocates from a core.Arena; C# allocates each symbolExtra with `new`.
/// </summary>
public sealed class SymbolExtraArena
{
    internal symbolExtra New() => new();
}

/// <summary>
/// SymbolWithData is a helper structure that contains both a Symbol and its associated symbolData. As in Go, both are
/// allocated as one: the class adds the fields of Go's symbolData to those of a Symbol, and is what <c>Symbol.data</c>
/// refers to. A symbol that shares the data of another is a plain Symbol.
/// </summary>
public sealed class SymbolWithData : Symbol
{
    internal string name = ""; // Go zero value
    internal Node[] declarations;
    internal Node valueDeclaration;
    internal Symbol parent;
    internal symbolExtra extra;

    /// <summary>Initializes a SymbolWithData instance and returns the embedded Symbol.</summary>
    public Symbol Initialize()
    {
        data = this;
        return this;
    }
}

/// <summary>
/// SymbolTable (Go: <c>type SymbolTable = *SymbolMap</c>; the C# class carries the Go SymbolTable name).
///
/// A SymbolTable maps names to symbols and iterates in insertion order, like Strada's Map, so that iterating a table
/// is deterministic and visits symbols in the order the binder and checker added them. A null SymbolTable is an empty
/// table that can be read and iterated but not written, like a nil map: the read-only operations are extension
/// methods in <see cref="SymbolTableExtensions"/> and accept a null receiver.
///
/// The entries are kept in insertion order in one list. Most tables are small, so a table is searched linearly until
/// it has more than symbolTableLinearMax entries, and only then gets a hash index of entry positions. An entry does not
/// store its key as the key is almost always the symbol's own name. In the rare cases when a symbol has a different
/// name, the table stores a proxy symbol with the new name and a reference to the original symbol in the parent field.
///
/// A table must not be changed with Set or Delete while it is being iterated.
/// </summary>
public sealed class SymbolTable
{
    internal const int symbolTableLinearMax = 16;

    // Go: entries []*Symbol. The slice is written out as an array and a count: a List would be one more object per table.
    private Symbol[] entries = [];
    private int count;

    /// <summary>
    /// Open addressing table of entry positions plus one (0 is empty), only past symbolTableLinearMax. Go's index holds the
    /// positions only. Here some bits of the key's hash are below the position, so that a probe can skip most other keys
    /// without following entry, symbol, data and name to compare them. With 5 to 16 entries this array holds their tags.
    /// </summary>
    private uint[] index;

    private const int HashBits = 8;
    private const uint HashMask = (1u << HashBits) - 1;

    internal SymbolTable(int capacity)
    {
        if (capacity > 0)
        {
            entries = new Symbol[capacity];
            if (capacity > symbolTableLinearMax)
            {
                index = new uint[indexSizeFor(capacity)];
            }
        }
    }

    internal int Count => count;

    // Go hashes with maphash and a random per-process seed; only lookup cost depends on the hash, never ordering.
    // Here a fixed hash over the UTF-16 code units, two at a time (the shape of the non-randomized string hash .NET's
    // Dictionary starts with), plus a finalizer for the power-of-two mask: the default randomized Marvin hash costs more.
    internal static uint hash(string key)
    {
        var words = MemoryMarshal.Cast<char, uint>(key.AsSpan());
        uint h1 = (5381 << 16) + 5381;
        var h2 = h1;
        var i = 0;
        for (; i + 1 < words.Length; i += 2)
        {
            h1 = (BitOperations.RotateLeft(h1, 5) + h1) ^ words[i];
            h2 = (BitOperations.RotateLeft(h2, 5) + h2) ^ words[i + 1];
        }
        if (i < words.Length)
        {
            h1 = (BitOperations.RotateLeft(h1, 5) + h1) ^ words[i];
        }
        if ((key.Length & 1) != 0)
        {
            h2 = (BitOperations.RotateLeft(h2, 5) + h2) ^ key[^1];
        }
        var h = h1 + h2 * 1566083941;
        h ^= h >> 15;
        h *= 0x2c1b3c6d;
        h ^= h >> 12;
        return h;
    }

    public string KeyAt(int i) => entries[i].Name();

    public Symbol SymbolAt(int i)
    {
        var symbol = entries[i];
        if (symbol.flags == SymbolFlags.NameProxy)
        {
            symbol = symbol.data.parent;
        }
        return symbol;
    }

    /// <summary>Set replaces the symbol of an existing key in place, keeping its position, or adds the key at the end.</summary>
    public void Set(string key, Symbol symbol) => setOrAdd(key, symbol, true);

    /// <summary>AddIfAbsent adds the symbol only if the key is not already present and returns true if the symbol was added.</summary>
    public bool AddIfAbsent(string key, Symbol symbol) => setOrAdd(key, symbol, false);

    private bool setOrAdd(string key, Symbol symbol, bool replace)
    {
        if (TryAdd(key, symbol, out var found))
        {
            return true;
        }
        if (replace)
        {
            entries[found] = makeEntry(key, symbol);
        }
        return replace;
    }

    /// <summary>Adds the symbol at the end if the key is not present. Either way, position is where the key is.</summary>
    internal bool TryAdd(string key, Symbol symbol, out int position)
    {
        var h = index == null ? 0 : hasTags ? tag(key) : hash(key);
        position = index == null ? findLinear(key) : hasTags ? findTagged(key, (byte)h) : findIndexed(key, h);
        if (position >= 0)
        {
            return false;
        }
        position = count;
        if (count == entries.Length)
        {
            // Most tables hold one or two entries, so start with room for two rather than growing from one.
            Array.Resize(ref entries, Math.Max(2, count * 2));
        }
        entries[count] = makeEntry(key, symbol);
        count++;
        if (index != null && !hasTags && count * 4 <= index.Length * 3)
        {
            insertIndex(h, position);
        }
        else if (hasTags && count <= symbolTableLinearMax)
        {
            tags[position] = (byte)h;
        }
        else if (count > symbolTableUntaggedMax)
        {
            buildIndex();
        }
        return true;
    }

    internal int findPosition(string key) =>
        index == null ? findLinear(key) : hasTags ? findTagged(key, tag(key)) : findIndexed(key, hash(key));

    // C#-only: a table with 5 to 16 entries has a tag of one byte for each entry in place of the index. One vector
    // instruction compares the tag of a key with all of them, so a lookup follows the references from an entry to its name
    // only where the tag is the same. Most lookups find nothing: a property that an object type does not have is looked up
    // in the global type Object, too, which has 7 members (3 of 8 million lookups in the tests of react-hook-form).
    private const int symbolTableUntaggedMax = 4;
    private const int tagWords = symbolTableLinearMax / sizeof(uint);

    private bool hasTags => index != null && index.Length == tagWords;

    private Span<byte> tags => MemoryMarshal.AsBytes(index.AsSpan());

    // From cheap parts of the name. Equal names have equal tags; the names decide if the tags are equal.
    private static byte tag(string key) =>
        string.IsNullOrEmpty(key) ? (byte)0 : (byte)(((key[0] * 31u + key[^1]) * 31u + (uint)key.Length) * 0x9e3779b1u >> 24);

    private int findTagged(string key, byte tag)
    {
        var matches = Vector128.Equals(Vector128.Create<uint>(index).AsByte(), Vector128.Create(tag)).ExtractMostSignificantBits();
        for (matches &= (1u << count) - 1; matches != 0; matches &= matches - 1)
        {
            var i = BitOperations.TrailingZeroCount(matches);
            if (sameKey(entries[i].data.name, key))
            {
                Debug.Assert(findLinear(key) == i);
                return i;
            }
        }
        Debug.Assert(findLinear(key) < 0);
        return -1;
    }

    private int findLinear(string key)
    {
        var entries = this.entries.AsSpan(0, count);
        for (var i = 0; i < entries.Length; i++)
        {
            if (sameKey(entries[i].data.name, key)) // KeyAt(i)
            {
                return i;
            }
        }
        return -1;
    }

    // Go: name == key. The reference and length tests are inlined here, so most mismatches in a scan cost no call.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool sameKey(string name, string key) =>
        (object)name == key || name is not null && key is not null && name.Length == key.Length && name.AsSpan().SequenceEqual(key);

    private int findIndexed(string key, uint h)
    {
        var slots = index;
        var mask = (uint)(slots.Length - 1);
        for (var i = (h >> HashBits) & mask; ; i = (i + 1) & mask)
        {
            var slot = slots[i];
            if (slot == 0)
            {
                return -1;
            }
            if (((slot ^ h) & HashMask) == 0 && KeyAt((int)(slot >> HashBits) - 1) == key)
            {
                return (int)(slot >> HashBits) - 1;
            }
        }
    }

    private static Symbol makeEntry(string key, Symbol symbol)
    {
        if (key == symbol.Name())
        {
            return symbol;
        }
        var proxy = AstUtil.NewSymbol();
        proxy.flags = SymbolFlags.NameProxy;
        proxy.data.name = key;
        proxy.data.parent = symbol;
        return proxy;
    }

    private static int indexSizeFor(int n)
    {
        var size = 32;
        while (size * 3 < n * 4)
        {
            size *= 2;
        }
        return size;
    }

    private void insertIndex(uint h, int position)
    {
        var mask = (uint)(index.Length - 1);
        var i = (h >> HashBits) & mask;
        while (index[i] != 0)
        {
            i = (i + 1) & mask;
        }
        index[i] = (uint)(position + 1) << HashBits | h & HashMask;
    }

    /// <summary>Indexes all entries, or gives them tags if they are few.</summary>
    private void buildIndex()
    {
        if (count <= symbolTableLinearMax && (index == null || hasTags))
        {
            index ??= new uint[tagWords];
            for (var i = 0; i < count; i++)
            {
                tags[i] = tag(KeyAt(i));
            }
            return;
        }
        Debug.Assert(count < 1 << (32 - HashBits));
        var indexLen = indexSizeFor(count);
        if (index == null || index.Length < indexLen)
        {
            index = new uint[indexLen];
        }
        for (var i = 0; i < count; i++)
        {
            insertIndex(hash(KeyAt(i)), i);
        }
    }

    public void Delete(string key)
    {
        var d = findPosition(key);
        if (d < 0)
        {
            return;
        }
        count--;
        Array.Copy(entries, d + 1, entries, d, count - d);
        entries[count] = null;
        if (index != null)
        {
            Array.Clear(index);
            buildIndex();
        }
    }

    internal SymbolTable CloneTable()
    {
        var clone = new SymbolTable(0) { entries = entries.AsSpan(0, count).ToArray(), count = count };
        if (count > symbolTableUntaggedMax)
        {
            if (index.Length == (count <= symbolTableLinearMax ? tagWords : indexSizeFor(count)))
            {
                clone.index = index.AsSpan().ToArray(); // same positions, so no key is hashed again
            }
            else
            {
                // A table that was cleared and used again (Checker.layoutMembers) keeps the index of its largest use.
                clone.buildIndex();
            }
        }
        return clone;
    }

    internal void ClearTable()
    {
        Array.Clear(entries, 0, count);
        count = 0;
        if (index != null)
        {
            Array.Clear(index);
        }
    }
}

/// <summary>Nil-receiver-safe SymbolTable operations (Go methods on a nil *SymbolMap).</summary>
public static class SymbolTableExtensions
{
    public static int Find(this SymbolTable m, string key) => m == null ? -1 : m.findPosition(key);

    public static int Len(this SymbolTable m) => m == null ? 0 : m.Count;

    public static Symbol Get(this SymbolTable m, string key)
    {
        var i = m.Find(key);
        if (i >= 0)
        {
            return m.SymbolAt(i);
        }
        return null;
    }

    public static (Symbol symbol, bool ok) Lookup(this SymbolTable m, string key)
    {
        var i = m.Find(key);
        if (i >= 0)
        {
            return (m.SymbolAt(i), true);
        }
        return (null, false);
    }

    /// <summary>All iterates over the keys and symbols of the table in insertion order (allocation-free).</summary>
    public static SymbolTableEnumerable All(this SymbolTable m) => new(m);

    public static IEnumerable<string> Keys(this SymbolTable m)
    {
        var n = m.Len();
        for (var i = 0; i < n; i++)
        {
            yield return m.KeyAt(i);
        }
    }

    public static IEnumerable<Symbol> Values(this SymbolTable m)
    {
        var n = m.Len();
        for (var i = 0; i < n; i++)
        {
            yield return m.SymbolAt(i);
        }
    }

    public static SymbolTable Clone(this SymbolTable m) => m?.CloneTable();

    public static void Clear(this SymbolTable m)
    {
        if (m != null && m.Count != 0)
        {
            m.ClearTable();
        }
    }
}

/// <summary>Struct enumerable over (key, symbol) pairs of a possibly-null SymbolTable.</summary>
public readonly struct SymbolTableEnumerable(SymbolTable table)
{
    public Enumerator GetEnumerator() => new(table);

    public struct Enumerator
    {
        private readonly SymbolTable _table;
        private readonly int _count;
        private int _i;

        internal Enumerator(SymbolTable table)
        {
            _table = table;
            _count = table.Len();
            _i = -1;
        }

        public bool MoveNext() => ++_i < _count;

        public readonly (string Key, Symbol Symbol) Current => (_table.KeyAt(_i), _table.SymbolAt(_i));
    }
}

public static partial class AstUtil
{
    public static Symbol NewSymbol() => new SymbolWithData().Initialize();

    public static SymbolTable NewSymbolTable() => NewSymbolTableWithCapacity(0);

    public static SymbolTable NewSymbolTableWithCapacity(int capacity) => new(capacity);

    /// <summary>SymbolTableOf returns a new table holding symbol under name.</summary>
    public static SymbolTable SymbolTableOf(string name, Symbol symbol)
    {
        var m = NewSymbolTableWithCapacity(1);
        m.Set(name, symbol);
        return m;
    }

    /// <summary>
    /// GetSourceFileOfSymbol returns the owning file of a published binder symbol, or null for a non-file-owned symbol,
    /// even if it borrows declarations from a file. Ownership recovery walks only the first declaration's AST parents.
    /// </summary>
    public static SourceFile GetSourceFileOfSymbol(Symbol symbol)
    {
        Debug.Assert(symbol != null, "Expected a symbol");
        if ((symbol.Flags() & SymbolFlags.Transient) != 0)
        {
            return null;
        }
        if (symbol.Declarations() == null || symbol.Declarations().Length == 0)
        {
            // A class's implicit prototype has no declaration of its own.
            Debug.Assert((symbol.Flags() & SymbolFlags.Prototype) != 0, "File-bound symbol has no declarations");
            Debug.Assert(symbol.Parent() != null && (symbol.Parent().Flags() & SymbolFlags.Class) != 0, "Prototype has no declaring class");
            symbol = symbol.Parent();
            Debug.Assert((symbol.Flags() & SymbolFlags.Transient) == 0, "Prototype parent is not file-bound");
            Debug.Assert(symbol.Declarations() != null && symbol.Declarations().Length != 0, "Prototype parent has no declarations");
        }
        var file = GetSourceFileOfNode(symbol.Declarations()[0]);
        Debug.Assert(file != null, "File-bound declaration has no source file");
        return file;
    }

    /// <summary>
    /// DIVERGENCE (UTF-16): Go uses the byte "\xFE", an invalid UTF-8 sequence that never occurs in an IdentifierName.
    /// C# strings are UTF-16, so the sentinel is the noncharacter U+FFFE (one code unit, so `name[0]` checks still
    /// work; use <see cref="InternalSymbolNamePrefixChar"/> where Go compares `name[0] == '\xFE'`).
    /// </summary>
    public const string InternalSymbolNamePrefix = "\uFFFE";

    public const char InternalSymbolNamePrefixChar = '\uFFFE';

    public const string InternalSymbolNameCall = InternalSymbolNamePrefix + "call"; // Call signatures
    public const string InternalSymbolNameConstructor = InternalSymbolNamePrefix + "constructor"; // Constructor implementations
    public const string InternalSymbolNameNew = InternalSymbolNamePrefix + "new"; // Constructor signatures
    public const string InternalSymbolNameIndex = InternalSymbolNamePrefix + "index"; // Index signatures
    public const string InternalSymbolNameExportStar = InternalSymbolNamePrefix + "export"; // Module export * declarations
    public const string InternalSymbolNameGlobal = InternalSymbolNamePrefix + "global"; // Global self-reference
    public const string InternalSymbolNameMissing = InternalSymbolNamePrefix + "missing"; // Indicates missing symbol
    public const string InternalSymbolNameType = InternalSymbolNamePrefix + "type"; // Anonymous type literal symbol
    public const string InternalSymbolNameObject = InternalSymbolNamePrefix + "object"; // Anonymous object literal declaration
    public const string InternalSymbolNameJSXAttributes = InternalSymbolNamePrefix + "jsxAttributes"; // Anonymous JSX attributes object literal declaration
    public const string InternalSymbolNameClass = InternalSymbolNamePrefix + "class"; // Unnamed class expression
    public const string InternalSymbolNameFunction = InternalSymbolNamePrefix + "function"; // Unnamed function expression
    public const string InternalSymbolNameComputed = InternalSymbolNamePrefix + "computed"; // Computed property name declaration with dynamic name
    public const string InternalSymbolNameAssignmentDeclaration = InternalSymbolNamePrefix + "assignment"; // Assignment declarations
    public const string InternalSymbolNameInstantiationExpression = InternalSymbolNamePrefix + "instantiationExpression"; // Instantiation expressions
    public const string InternalSymbolNameImportAttributes = InternalSymbolNamePrefix + "importAttributes";
    public const string InternalSymbolNameExportEquals = "export="; // Export assignment symbol
    public const string InternalSymbolNameDefault = "default"; // Default export symbol (technically not wholly internal, but included here for usability)
    public const string InternalSymbolNameThis = "this";
    public const string InternalSymbolNameModuleExports = "module.exports";

    public static string SymbolName(Symbol symbol)
    {
        if (symbol.ValueDeclaration() != null && IsPrivateIdentifierClassElementDeclaration(symbol.ValueDeclaration()))
        {
            return symbol.ValueDeclaration().Name().Text();
        }
        return symbol.Name();
    }

    /// <summary>EscapeAllInternalSymbolNames replaces internal symbol name markers with "__".</summary>
    public static string EscapeAllInternalSymbolNames(string name) => name.Replace(InternalSymbolNamePrefix, "__", StringComparison.Ordinal);

    public static string EscapeInternalSymbolName(string name)
    {
        if (name.StartsWith(InternalSymbolNamePrefix, StringComparison.Ordinal))
        {
            return "__" + name[InternalSymbolNamePrefix.Length..];
        }
        return name;
    }

    /// <summary>
    /// EscapeSymbolName converts a binder symbol name into its escaped "__String" form. Internal names (prefixed with
    /// the sentinel) become "__"-prefixed, and user names that already begin with "__" gain an extra leading underscore
    /// so they can be distinguished from internal names.
    /// </summary>
    public static string EscapeSymbolName(string name)
    {
        if (name.StartsWith(InternalSymbolNamePrefix, StringComparison.Ordinal))
        {
            return "__" + name[InternalSymbolNamePrefix.Length..];
        }
        if (name.Length >= 2 && name[0] == '_' && name[1] == '_')
        {
            return "_" + name;
        }
        return name;
    }
}
