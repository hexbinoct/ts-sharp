// A step of the build for Windows: changes ILC's object file before the linker sees it (TsSharp.Gc.Windows.targets, docs/GC-WINDOWS.md).
//
// 1. Names. Where the program calls X, it shall call __wrap_X, which is ours, while X remains .NET's, for our function to fall back to. lld does that
//    with --wrap. Microsoft's linker cannot, but a name in the object file is easily changed.
// 2. Write barriers. "a.b = c" is: rcx = address of b, rdx = c, call RhpAssignRef. For a collector that needs no records the call is one instruction, and that
//    has room where the call is: mov [rcx], rdx in 5 bytes instead of call in 5 bytes.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

public class EditObject : Microsoft.Build.Utilities.Task
{
    [Microsoft.Build.Framework.Required] public string ObjectFile { get; set; }
    [Microsoft.Build.Framework.Required] public string OutputFile { get; set; }
    /// <summary>Gets the number of stores, as C++. The collector does not switch barriers on unless it finds as many (patch.cpp).</summary>
    [Microsoft.Build.Framework.Required] public string CountFile { get; set; }
    /// <summary>Functions that get another name, with ; between them.</summary>
    public string Wrap { get; set; }
    /// <summary>Whether to replace the calls of write barriers.</summary>
    public bool Inline { get; set; }

    private byte[] _file;
    private long _strings;

    private int I32(long at) => BitConverter.ToInt32(_file, (int)at);
    private uint U32(long at) => BitConverter.ToUInt32(_file, (int)at);
    private ushort U16(long at) => BitConverter.ToUInt16(_file, (int)at);

    private string Text(long at, int most)
    {
        long end = at;
        while (end < at + most && _file[end] != 0) end++;
        return Encoding.ASCII.GetString(_file, (int)at, (int)(end - at));
    }

    // Compiled code must not call a helper for allocations or stores that we do not know: it could leave a header's space, or store a
    // reference that nobody hears of.
    private static readonly HashSet<string> s_known = new HashSet<string> {
        "RhpNewFast", "RhpNewFinalizable", "RhpNewArrayFast", "RhpNewPtrArrayFast", "RhNewString", "RhAllocateNewArray", "RhAllocateNewObject",
        "RhpAssignRef", "RhpCheckedAssignRef", "RhpCheckedLockCmpXchg", "RhpCheckedXchg", "RhBulkMoveWithWriteBarrier" };
    private static readonly Regex s_helper = new Regex("^Rh.*(New|AssignRef|Xchg|WriteBarrier)");

    public override bool Execute()
    {
        // COFF: a header, a table of sections, and at the end the symbols and right behind them the names that are longer than 8 letters. With more than
        // 65,279 sections it is the form that cl.exe calls /bigobj: another header, and symbols of 20 bytes instead of 18.
        _file = File.ReadAllBytes(ObjectFile);
        bool isBig = U16(0) == 0 && U16(2) == 0xFFFF && U16(4) >= 2;
        if (U16(isBig ? 6 : 0) != 0x8664)
        {
            Log.LogError(ObjectFile + " is no object file for x64");
            return false;
        }
        int sectionCount = isBig ? I32(44) : U16(2), symbolSize = isBig ? 20 : 18;
        long sections = isBig ? 56 : 20, symbols = U32(isBig ? 48 : 8), symbolCount = U32(isBig ? 52 : 12);
        _strings = symbols + symbolCount * symbolSize;
        int stringSize = I32(_strings);
        if (_strings + stringSize != _file.Length)
        {
            Log.LogError("The names are not at the end of " + ObjectFile);
            return false;
        }

        var wrap = new HashSet<string>((Wrap ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries));
        var barriers = new HashSet<uint>();
        var names = new MemoryStream();
        for (long i = 0; i < symbolCount; i++)
        {
            long at = symbols + i * symbolSize;
            bool isUndefined = (isBig ? I32(at + 12) : U16(at + 12)) == 0 && _file[at + symbolSize - 2] == 2; // external
            if (isUndefined && I32(at) == 0)
            {
                string name = Text(_strings + U32(at + 4), 100);
                if (s_helper.IsMatch(name) && !s_known.Contains(name))
                {
                    Log.LogError("The program calls " + name + ", which the garbage collector of ts-sharp does not know");
                }
                if (name == "RhpAssignRef" || name == "RhpCheckedAssignRef") barriers.Add((uint)i);
                if (wrap.Contains(name))
                {
                    BitConverter.GetBytes(stringSize + (int)names.Length).CopyTo(_file, (int)at + 4);
                    byte[] text = Encoding.ASCII.GetBytes("__wrap_" + name + "\0");
                    names.Write(text, 0, text.Length);
                }
            }
            i += _file[at + symbolSize - 1]; // more records that belong to this one
        }
        BitConverter.GetBytes(stringSize + (int)names.Length).CopyTo(_file, (int)_strings);

        int calls = 0;
        if (Inline && !ReplaceBarriers(sections, sectionCount, barriers, out calls)) return false;
        if (Log.HasLoggedErrors) return false;
        using (var output = File.Create(OutputFile))
        {
            output.Write(_file, 0, _file.Length);
            names.WriteTo(output);
        }
        File.WriteAllText(CountFile, "extern \"C\" { extern const int tsgcInlinedStores; const int tsgcInlinedStores = " + calls + "; }\n");
        return true;
    }

    private static readonly byte[] s_store = { 0x3E, 0x48, 0x89, 0x51, 0x00 }; // mov ds:[rcx + 0], rdx

    private bool ReplaceBarriers(long sections, int sectionCount, HashSet<uint> barriers, out int calls)
    {
        calls = 0;
        int others = 0, alike = 0;
        for (int s = 0; s < sectionCount; s++)
        {
            long section = sections + 40L * s;
            uint flags = U32(section + 36);
            if ((flags & 0x20000000) == 0) continue; // not executable
            long data = U32(section + 20), size = U32(section + 16), relocations = U32(section + 24), count = U16(section + 32);
            string name = _file[section] == '/' ? Text(_strings + int.Parse(Text(section + 1, 7)), 100) : Text(section, 8);
            // More than 65,534: then the number is in the first one.
            bool isMany = (flags & 0x01000000) != 0 && count == 0xFFFF;
            if (isMany)
            {
                count = U32(relocations) - 1;
                relocations += 10;
            }
            long kept = relocations;
            for (long r = relocations; r < relocations + count * 10; r += 10)
            {
                if (!barriers.Contains(U32(r + 4)))
                {
                    if (kept != r) Buffer.BlockCopy(_file, (int)r, _file, (int)kept, 10);
                    kept += 10;
                    continue;
                }
                long at = data + U32(r) - 1;
                // As "store; ret" it would fit, too, but behind the end of a function's frame .NET could not unwind from a store to null.
                if (_file[at] == 0xE9) Log.LogError("The compiler jumps to a write barrier, which this step does not know");
                if (_file[at] != 0xE8 || U16(r + 8) != 4) // call, and a distance of 32 bits from the end of these
                {
                    others++;
                    Buffer.BlockCopy(_file, (int)r, _file, (int)kept, 10);
                    kept += 10;
                    continue;
                }
                if (!name.StartsWith(".managedcode", StringComparison.Ordinal)) Log.LogError("A write barrier in " + name + ": patch.cpp only looks into .managedcode");
                s_store.CopyTo(_file, (int)at);
                calls++; // and its relocation goes away
            }
            count = (kept - relocations) / 10;
            if (isMany) BitConverter.GetBytes((uint)count + 1).CopyTo(_file, (int)relocations - 10);
            else BitConverter.GetBytes((ushort)count).CopyTo(_file, (int)section + 32);
            // The collector finds them by their bytes when it wants calls again (patch.cpp), so there must not be others like them.
            for (long at = data; at <= data + size - 5; at++)
            {
                if (_file[at] == 0x3E && _file[at + 1] == 0x48 && _file[at + 2] == 0x89 && _file[at + 3] == 0x51 && _file[at + 4] == 0x00) alike++;
            }
        }
        if (alike != calls) Log.LogError(alike + " places in the code look like the " + calls + " write barriers");
        Log.LogMessage(Microsoft.Build.Framework.MessageImportance.High, "Write barriers: " + calls + " inlined, " + others + " left as calls");
        return !Log.HasLoggedErrors;
    }
}
