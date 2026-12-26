// C#-only (no Go counterpart): what is the same in each checker of a program.
// Copyright (c) Microsoft Corporation. Licensed under the Apache License, Version 2.0.
#nullable disable
using System.Collections.Generic;
using TsSharp.Ast;

namespace TsSharp.Checking;

/// <summary>
/// What the files of a program declare for all others: global symbols, and augmentations of modules. Go looks at all files for them, and
/// puts the symbols into a new table, with each checker. In an editor that is with each letter, for some thousand symbols of the libraries,
/// and nearly all files are modules that declare nothing for others. So the checkers of a program share this, and programs do that
/// differ only in such modules. It does not change.
/// </summary>
public sealed class GlobalSymbols
{
    /// <summary>The files that declare something for others, in the order of the program.</summary>
    internal readonly SourceFile[] files;

    /// <summary>
    /// The first symbol of each name, or null if the checker has to do it itself: when a symbol is merged with an alias, what that means can
    /// depend on the symbols that are there already, and so can the text of an error. The first entry is for <c>globalThis</c>.
    /// </summary>
    internal readonly SymbolTable table;

    /// <summary>The others, which a checker merges with those.</summary>
    internal readonly List<Symbol> duplicates = [];

    /// <summary>For <c>declare module "name"</c> in files that are no modules.</summary>
    internal readonly List<Symbol> ambientModules = [];

    /// <summary>The number of global symbols, or a little more.</summary>
    internal readonly int capacity;

    private GlobalSymbols(SourceFile[] files, Symbol globalThis)
    {
        this.files = files;
        foreach (var file in files)
        {
            capacity += AstUtil.IsExternalOrCommonJSModule(file) ? file.GlobalExports.Len() : file.Locals.Len();
        }
        table = AstUtil.NewSymbolTableWithCapacity(capacity + 1);
        table.Set(globalThis.Name(), globalThis);
        // By position in the table: the flags of all symbols with that name.
        Dictionary<int, SymbolFlags> merged = null;
        foreach (var file in files)
        {
            if (!AstUtil.IsExternalOrCommonJSModule(file))
            {
                foreach (var (_, symbol) in file.Locals.All())
                {
                    if (IsAmbientModule(symbol))
                    {
                        ambientModules.Add(symbol);
                    }
                    else if (!table.TryAdd(symbol.Name(), symbol, out var position))
                    {
                        merged ??= [];
                        if (!merged.TryGetValue(position, out var flags))
                        {
                            flags = table.SymbolAt(position).Flags();
                        }
                        if (position == 0 || ((flags | symbol.Flags()) & SymbolFlags.Alias) != 0 || !CheckerUtil.canMergeSymbols(flags, symbol.Flags()))
                        {
                            table = null;
                            return;
                        }
                        merged[position] = flags | symbol.Flags();
                        duplicates.Add(symbol);
                    }
                }
            }
            if (file.Symbol != null)
            {
                foreach (var (name, symbol) in file.GlobalExports.All())
                {
                    table.TryAdd(name, symbol, out _);
                }
            }
        }
    }

    internal static bool IsAmbientModule(Symbol symbol) => (symbol.Flags() & SymbolFlags.Module) != 0 && AstUtil.IsAmbientModuleSymbolName(symbol.Name());

    /// <param name="allFiles">Of the program. They are bound.</param>
    public static GlobalSymbols Create(SourceFile[] allFiles)
    {
        var files = new List<SourceFile>();
        foreach (var file in allFiles)
        {
            if (HasGlobals(file))
            {
                files.Add(file);
            }
        }
        // Each checker has its own.
        var globalThis = AstUtil.NewSymbol();
        globalThis.SetName("globalThis");
        return new GlobalSymbols(files.ToArray(), globalThis);
    }

    /// <summary>Whether a bound file declares something for others.</summary>
    internal static bool HasGlobals(SourceFile file) =>
        !AstUtil.IsExternalOrCommonJSModule(file) || file.PatternAmbientModules is { Count: > 0 } || file.ModuleAugmentations is { Count: > 0 } || file.GlobalExports.Len() != 0;
}
