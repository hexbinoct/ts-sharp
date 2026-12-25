// What is on the heap of a running .NET process (a JIT build): bytes by type, bytes that only one field keeps alive, how the
// values of each field are spread, how full collections are, and strings and arrays that exist more than once.
//   heapwalk PID OUTFILE [--flat] [--top N]        --flat: no dominators, for heaps of several GB
// scripts/live_heap.py starts the compiler and calls this at the right moment. See docs/LIVE-HEAP.md.
using System.Collections.Immutable; using System.Runtime.InteropServices; using System.Text;
using Microsoft.Diagnostics.Runtime;
int pid = int.Parse(args[0]); string outp = args[1]; bool flat = args.Contains("--flat");
int top = args.Contains("--top") ? int.Parse(args[Array.IndexOf(args, "--top") + 1]) : 45;
using var dt = DataTarget.AttachToProcess(pid, true);
using var rt = dt.ClrVersions[0].CreateRuntime(DacPath(), true);
// The package looks for the DAC on a symbol server; it is in the folder of the runtime that both processes use.
static string DacPath() => Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location), OperatingSystem.IsMacOS() ? "libmscordaccore.dylib" : OperatingSystem.IsWindows() ? "mscordaccore.dll" : "libmscordaccore.so");
var heap = rt.Heap; var rd = dt.DataReader;
var w = new StreamWriter(outp);
var sw = System.Diagnostics.Stopwatch.StartNew();
// types
var typeIdx = new Dictionary<ulong, int>(); var types = new List<TInfo>();
int TypeOf(ClrType t) { if (typeIdx.TryGetValue(t.MethodTable, out var i)) return i; i = types.Count; typeIdx[t.MethodTable] = i; types.Add(new TInfo(t)); return i; }
var addrs = new List<ulong>(4_000_000); var tid = new List<int>(4_000_000); var sizes = new List<uint>(4_000_000);
// memory: windowed copy of segments (sorted walk)
byte[] win = Array.Empty<byte>(); ulong winStart = 0; int winLen = 0;
var segs = heap.Segments.OrderBy(s => s.Start).ToArray();
ReadOnlySpan<byte> Mem(ulong a, int n)
{
    if (a >= winStart && a + (ulong)n <= winStart + (ulong)winLen) return win.AsSpan((int)(a - winStart), n);
    int want = Math.Max(n, 32 << 20); if (win.Length < want) win = new byte[want];
    winStart = a; winLen = rd.Read(a, win.AsSpan(0, want));
    if (winLen < n) { return default; }
    return win.AsSpan(0, n);
}
long freeB = 0;
foreach (var seg in segs)
    foreach (var o in seg.EnumerateObjects())
    {
        if (o.Type == null) continue;
        if (o.IsFree) { freeB += (long)o.Size; continue; }
        addrs.Add(o.Address); tid.Add(TypeOf(o.Type)); sizes.Add((uint)Math.Min((o.Size + 7) & ~7ul, uint.MaxValue));
    }
int n = addrs.Count; long total = 0; foreach (var s in sizes) total += s;
Console.Error.WriteLine($"{n} objects {total >> 20} MB, free {freeB >> 20} MB, {sw.Elapsed.TotalSeconds:F1}s");
var addrArr = addrs.ToArray(); addrs = null;
int Find(ulong a) { int i = Array.BinarySearch(addrArr, a); return i; }
// graph
int[] refStart = null; List<int> refs = null; 
bool[] live = null; int[] idom = null; long[] retained = null; int[] order = null;
if (!flat)
{
    refStart = new int[n + 1]; refs = new List<int>(n * 3);
    for (int i = 0; i < n; i++)
    {
        refStart[i] = refs.Count; var t = types[tid[i]];
        if (!t.HasRefs) continue;
        var m = Mem(addrArr[i], (int)sizes[i] - 8); if (m.IsEmpty) continue;
        void Do(ulong a) { if (a != 0) { int j = Find(a); if (j >= 0) refs.Add(j); } }
        if (t.IsArray)
        {
            int len = BitConverter.ToInt32(m[8..]);
            if (t.ElemRefs != null) for (int k = 0; k < len; k++) foreach (var ro in t.ElemRefs) { Do(BitConverter.ToUInt64(m[(16 + k * t.ElemSize + ro)..])); }
        }
        else foreach (var ro in t.RefOffs) Do(BitConverter.ToUInt64(m[ro..]));
    }
    refStart[n] = refs.Count;
    var ra = CollectionsMarshal.AsSpan(refs).ToArray();
    // roots
    var roots = new HashSet<int>();
    foreach (var r in heap.EnumerateRoots()) { int j = Find(r.Object.Address); if (j >= 0) roots.Add(j); }
    Console.Error.WriteLine($"{ra.Length} refs, {roots.Count} roots, {sw.Elapsed.TotalSeconds:F1}s");
    // DFS postorder
    int N = n + 1; int root = n; var post = new int[N]; order = new int[N]; Array.Fill(post, -1); int pc = 0;
    var st = new Stack<(int, int)>(); var seen = new bool[N]; seen[root] = true;
    var rootArr = roots.ToArray();
    st.Push((root, 0));
    while (st.Count > 0)
    {
        var (v, k) = st.Pop();
        ReadOnlySpan<int> ch = v == root ? rootArr : ra.AsSpan(refStart[v], refStart[v + 1] - refStart[v]);
        bool pushed = false;
        for (; k < ch.Length; k++) if (!seen[ch[k]]) { seen[ch[k]] = true; st.Push((v, k + 1)); st.Push((ch[k], 0)); pushed = true; break; }
        if (!pushed) { order[pc] = v; post[v] = pc++; }
    }
    live = seen; long liveB = 0; int liveN = 0; for (int i = 0; i < n; i++) if (live[i]) { liveB += sizes[i]; liveN++; }
    w.WriteLine($"objects {n}, bytes {total / 1048576.0:F1} MB; reachable {liveN}, {liveB / 1048576.0:F1} MB; free {freeB / 1048576.0:F1} MB");
    // preds
    var pStart = new int[N + 1]; for (int v = 0; v < n; v++) if (live[v]) for (int e = refStart[v]; e < refStart[v + 1]; e++) pStart[ra[e] + 1]++;
    foreach (var r in rootArr) pStart[r + 1]++;
    for (int i = 0; i < N; i++) pStart[i + 1] += pStart[i];
    var pred = new int[pStart[N]]; var fill = (int[])pStart.Clone();
    for (int v = 0; v < n; v++) if (live[v]) for (int e = refStart[v]; e < refStart[v + 1]; e++) pred[fill[ra[e]]++] = v;
    foreach (var r in rootArr) pred[fill[r]++] = root;
    idom = new int[N]; Array.Fill(idom, -1); idom[root] = root; bool changed = true; int iter = 0;
    while (changed)
    {
        changed = false; iter++;
        for (int q = pc - 2; q >= 0; q--)
        {
            int v = order[q]; int nd = -1;
            for (int e = pStart[v]; e < pStart[v + 1]; e++)
            {
                int p = pred[e]; if (idom[p] < 0) continue;
                if (nd < 0) { nd = p; continue; }
                int a = p, b = nd; while (a != b) { while (post[a] < post[b]) a = idom[a]; while (post[b] < post[a]) b = idom[b]; }
                nd = a;
            }
            if (idom[v] != nd) { idom[v] = nd; changed = true; }
        }
    }
    retained = new long[N]; for (int i = 0; i < n; i++) if (live[i]) retained[i] = sizes[i];
    for (int q = 0; q < pc - 1; q++) { int v = order[q]; retained[idom[v]] += retained[v]; }
    Console.Error.WriteLine($"dominators {iter} iterations, {sw.Elapsed.TotalSeconds:F1}s");
}
else w.WriteLine($"objects {n}, bytes {total / 1048576.0:F1} MB; free {freeB / 1048576.0:F1} MB");
// per type
var cnt = new long[types.Count]; var byt = new long[types.Count]; var ret = new long[types.Count]; var perKind = new Dictionary<(int, int), long>();
for (int i = 0; i < n; i++)
{
    if (live != null && !live[i]) continue; int t = tid[i]; cnt[t]++; byt[t] += sizes[i];
    if (retained != null) { int d = idom[i]; bool same = false; if (d < n && tid[d] == t) same = true; if (!same) ret[t] += retained[i]; }
}
w.WriteLine("\n== types by own size (ret = dominated bytes, not counting an instance directly below its own type)");
w.WriteLine($"{"MB",8} {"count",9} {"avg",6} {"ret MB",8}  type");
var ord = Enumerable.Range(0, types.Count).OrderByDescending(t => byt[t]).ToArray();
foreach (var t in ord.Take(140)) w.WriteLine($"{byt[t] / 1048576.0,8:F2} {cnt[t],9} {(double)byt[t] / Math.Max(1, cnt[t]),6:F0} {ret[t] / 1048576.0,8:F1}  {types[t].Name}");
w.WriteLine($"all nodes: {ord.Where(t => types[t].IsNode).Sum(t => byt[t]) / 1048576.0:F1} MB in {ord.Where(t => types[t].IsNode).Sum(t => cnt[t])}");
// dominated by field
if (retained != null)
{
    var fld = new Dictionary<(int, string), (long b, long c)>();
    for (int i = 0; i < n; i++)
    {
        if (!live[i]) continue; var t = types[tid[i]]; if (t.IsArray || !t.HasRefs) continue;
        var m = Mem(addrArr[i], (int)sizes[i] - 8); if (m.IsEmpty) continue;
        foreach (var f in t.Fields) if (f.IsRef) { ulong a = BitConverter.ToUInt64(m[f.Off..]); if (a == 0) continue; int j = Find(a); if (j >= 0 && idom[j] == i) { ref var x = ref CollectionsMarshal.GetValueRefOrAddDefault(fld, (tid[i], f.Name), out _); x.b += retained[j]; x.c++; } }
    }
    w.WriteLine("\n== dominated bytes by field (nested counting possible)");
    foreach (var kv in fld.OrderByDescending(k => k.Value.b).Take(150)) w.WriteLine($"{kv.Value.b / 1048576.0,8:F2} {kv.Value.c,9}  {types[kv.Key.Item1].Name}.{kv.Key.Item2}");
    // roots of dominator tree
    w.WriteLine("\n== biggest single dominators below the root");
    foreach (int i in Enumerable.Range(0, n).Where(i => live[i] && idom[i] == n).OrderByDescending(i => retained[i]).Take(25)) w.WriteLine($"{retained[i] / 1048576.0,8:F2}  {types[tid[i]].Name}");
}
// field histograms (top types), arrays, collections
var topSet = new HashSet<int>(ord.Where(t => !types[t].IsArray && types[t].Name != "System.String").Take(top));
var hist = topSet.ToDictionary(t => t, t => types[t].Fields.Select(f => new FStat()).ToArray());
var arr = new Dictionary<int, ArrStat>(); var lists = new Dictionary<int, (long c, long empty, long nullArr, long used, long cap)>(); var dicts = new Dictionary<int, (long c, long empty, long used, long cap)>();
var strOwner = new Dictionary<int, string>(); var strHash = new Dictionary<UInt128, (int c, int len)>(); long strB = 0, strC = 0; var strLen = new long[8]; var strLenB = new long[8];
long nonLatin = 0; var arrHash = new Dictionary<UInt128, (int c, uint size, int t)>();
long stEnt = 0, stCap = 0; var stSizes = new long[10]; var stTab = new List<(int, int)>(); int Clamp(int x, int hi) => x < hi ? x : hi;
for (int i = 0; i < n; i++)
{
    if (live != null && !live[i]) continue; int ti = tid[i]; var t = types[ti];
    if (t.Name == "System.String")
    {
        var m = Mem(addrArr[i], (int)sizes[i] - 8); if (m.IsEmpty) continue; int len = BitConverter.ToInt32(m[8..]); strB += sizes[i]; strC++;
        int b = len == 0 ? 0 : len <= 5 ? 1 : len <= 9 ? 2 : len <= 17 ? 3 : len <= 33 ? 4 : len <= 100 ? 5 : len <= 10000 ? 6 : 7; strLen[b]++; strLenB[b] += sizes[i];
        var bytes = m.Slice(12, len * 2); if (MemoryMarshal.Cast<byte, char>(bytes).ContainsAnyExceptInRange('\0', '\xff')) nonLatin += sizes[i];
        var h = System.IO.Hashing.XxHash128Shim.Hash(bytes); ref var x = ref CollectionsMarshal.GetValueRefOrAddDefault(strHash, h, out _); x.c++; x.len = len; continue;
    }
    if (t.IsArray)
    {
        var m = Mem(addrArr[i], (int)sizes[i] - 8); if (m.IsEmpty) continue; int len = BitConverter.ToInt32(m[8..]);
        ref var a = ref CollectionsMarshal.GetValueRefOrAddDefault(arr, ti, out _); a ??= new(); a.c++; a.b += sizes[i]; if (len == 0) a.empty++; a.len[Clamp(len, 6)]++;
        if (t.ElemSize > 0 && len > 0)
        {
            int k = len - 1; var body = m.Slice(16); int es = t.ElemSize;
            while (k >= 0 && body.Slice(k * es, es).IndexOfAnyExcept((byte)0) < 0) k--;
            a.tail += (long)(len - 1 - k) * es; long z = 0; for (int q = 0; q <= k; q++) if (body.Slice(q * es, es).IndexOfAnyExcept((byte)0) < 0) z++; a.holes += z * es;
            if (sizes[i] < 4096) { var h = System.IO.Hashing.XxHash128Shim.Hash(m.Slice(8, 8 + len * es)); ref var x = ref CollectionsMarshal.GetValueRefOrAddDefault(arrHash, h ^ (UInt128)(uint)ti, out _); x.c++; x.size = sizes[i]; x.t = ti; }
        }
        continue;
    }
    if (t.ListSizeOff > 0) { var m = Mem(addrArr[i], (int)sizes[i] - 8); if (!m.IsEmpty) { int used = BitConverter.ToInt32(m[t.ListSizeOff..]); ulong ap = BitConverter.ToUInt64(m[t.ListItemsOff..]); int cap = 0; if (ap != 0) { rd.Read(ap + 8, out cap); } ref var l = ref CollectionsMarshal.GetValueRefOrAddDefault(lists, ti, out _); l.c++; if (used == 0) l.empty++; l.used += used; l.cap += cap; } }
    if (t.Name == "Ast.SymbolTable" && t.Fields.Any(f => f.Name == "count"))
    {
        var m = Mem(addrArr[i], (int)sizes[i] - 8); int used = BitConverter.ToInt32(m[t.Fields.First(f => f.Name == "count").Off..]); ulong ap = BitConverter.ToUInt64(m[t.Fields.First(f => f.Name == "index").Off..]); ulong ep = BitConverter.ToUInt64(m[t.Fields.First(f => f.Name == "entries").Off..]);
        rd.Read(ep + 8, out int ecap); stEnt += used; stCap += ecap; stSizes[Clamp(used, 9)]++;
        if (ap != 0) { rd.Read(ap + 8, out int cap); stTab.Add((used, cap)); }
    }
    if (t.DictCountOff > 0) { var m = Mem(addrArr[i], (int)sizes[i] - 8); if (!m.IsEmpty) { int used = BitConverter.ToInt32(m[t.DictCountOff..]); ulong ap = BitConverter.ToUInt64(m[t.DictEntriesOff..]); int cap = 0; if (ap != 0) rd.Read(ap + 8, out cap); ref var l = ref CollectionsMarshal.GetValueRefOrAddDefault(dicts, ti, out _); l.c++; if (used == 0) l.empty++; l.used += used; l.cap += cap; } }
    if (hist.TryGetValue(ti, out var hs))
    {
        var m = Mem(addrArr[i], (int)sizes[i] - 8); if (m.IsEmpty) continue;
        for (int f = 0; f < hs.Length; f++)
        {
            var fi = t.Fields[f]; ulong v = fi.Size switch { 1 => m[fi.Off], 2 => BitConverter.ToUInt16(m[fi.Off..]), 4 => BitConverter.ToUInt32(m[fi.Off..]), 8 => BitConverter.ToUInt64(m[fi.Off..]), _ => 0 };
            var s = hs[f]; s.n++; if (v == 0) s.zero++; if (v < 256) s.b8++; if (v < 65536) s.b16++; if (v <= uint.MaxValue) s.b32++; if (v > s.max) s.max = v;
            if (s.top.Count < 64 || s.top.ContainsKey(v)) { CollectionsMarshal.GetValueRefOrAddDefault(s.top, v, out _)++; }
        }
    }
}
w.WriteLine($"\n== strings: {strC} {strB / 1048576.0:F1} MB; distinct {strHash.Count}; with chars > U+00FF {nonLatin / 1048576.0:F1} MB; duplicate bytes {strHash.Values.Sum(x => (long)(x.c - 1) * ((22 + x.len * 2 + 7) & ~7)) / 1048576.0:F1} MB");
string[] ln = ["0", "1-5", "6-9", "10-17", "18-33", "34-100", "101-10000", ">10000"]; for (int b = 0; b < 8; b++) w.WriteLine($"   len {ln[b],10}: {strLen[b],8} {strLenB[b] / 1048576.0,8:F2} MB");
w.WriteLine("\n== arrays: tail = trailing zero elements, holes = zero elements before the last used, dup = bytes of equal-content copies (<4 KB)");
var dupBy = arrHash.Values.GroupBy(x => x.t).ToDictionary(g => g.Key, g => g.Sum(x => (long)(x.c - 1) * x.size));
w.WriteLine($"{"MB",8} {"count",9} {"empty",8} {"tail MB",8} {"holes",8} {"dup MB",8}  len 0/1/2/3/4/5/6+  type");
foreach (var kv in arr.OrderByDescending(k => k.Value.b).Take(70)) { var a = kv.Value; w.WriteLine($"{a.b / 1048576.0,8:F2} {a.c,9} {a.empty,8} {a.tail / 1048576.0,8:F2} {a.holes / 1048576.0,8:F2} {dupBy.GetValueOrDefault(kv.Key) / 1048576.0,8:F2}  {string.Join("/", a.len)}  {types[kv.Key].Name}"); }
w.WriteLine("\n== List<T>: count, empty, used/capacity"); foreach (var kv in lists.OrderByDescending(k => k.Value.cap).Take(50)) w.WriteLine($"{kv.Value.c,9} {kv.Value.empty,8} {kv.Value.used,9}/{kv.Value.cap,-9} {types[kv.Key].Name}");
w.WriteLine("\n== Dictionary/HashSet: count, empty, used/capacity"); foreach (var kv in dicts.OrderByDescending(k => k.Value.cap).Take(70)) w.WriteLine($"{kv.Value.c,9} {kv.Value.empty,8} {kv.Value.used,9}/{kv.Value.cap,-9} {types[kv.Key].Name}");
w.WriteLine($"\n== symbol tables: entries {stEnt} of {stCap}; by size 0..9+ {string.Join("/", stSizes)}; indexed {stTab.Count} with {stTab.Sum(x => (long)x.Item1)} entries in {stTab.Sum(x => (long)x.Item2)} slots");
foreach (var g in stTab.GroupBy(x => x.Item2).OrderBy(g => g.Key)) w.WriteLine($"   slots {g.Key,7}: {g.Count(),6} tables, entries avg {g.Average(x => x.Item1):F0} min {g.Min(x => x.Item1)} max {g.Max(x => x.Item1)}");
w.WriteLine("\n== fields");
foreach (var t in ord.Where(topSet.Contains))
{
    w.WriteLine($"\n{types[t].Name}: {cnt[t]} x {(double)byt[t] / cnt[t]:F0} = {byt[t] / 1048576.0:F2} MB");
    for (int f = 0; f < types[t].Fields.Length; f++)
    {
        var fi = types[t].Fields[f]; var s = hist[t][f]; if (s.n == 0) continue; string P(long x) => $"{100.0 * x / s.n:F1}%";
        w.WriteLine($"   +{fi.Off,-3} {fi.Size} {fi.Name,-28} zero {P(s.zero),6}" + (fi.IsRef ? $" one-value {P(s.top.Values.Max())} distinct {(s.top.Count >= 64 ? ">=64" : s.top.Count)}" : $" <256 {P(s.b8),6} <64K {P(s.b16),6} <4G {P(s.b32),6} max {s.max} distinct {(s.top.Count >= 64 ? ">=64" : s.top.Count)} top {string.Join(" ", s.top.OrderByDescending(k => k.Value).Take(4).Select(k => $"{k.Key}:{P(k.Value)}"))}"));
    }
}
w.Dispose(); Console.Error.WriteLine($"done {sw.Elapsed.TotalSeconds:F1}s");

class ArrStat { public long c, b, empty, tail, holes; public long[] len = new long[7]; }
class FStat { public long n, zero, b8, b16, b32; public ulong max; public Dictionary<ulong, long> top = new(); }
record struct FI(string Name, int Off, int Size, bool IsRef);
class TInfo
{
    public ClrType T; public string Name; public bool IsArray, HasRefs, IsNode; public int[] RefOffs = [], ElemRefs; public int ElemSize; public FI[] Fields = []; public int ListSizeOff, ListItemsOff, DictCountOff, DictEntriesOff;
    static int PSize(ClrInstanceField f) => f.IsObjectReference ? 8 : f.Size;
    static void Walk(ClrType t, int baseOff, string prefix, List<FI> o, int depth)
    {
        foreach (var f in t.Fields)
        {
            int off = baseOff + f.Offset;
            if (f.IsObjectReference) o.Add(new(prefix + Clean(f.Name), off, 8, true));
            else if (f.IsValueType && f.Type != null && f.Type.Fields.Length > 0 && !f.Type.IsPrimitive && !f.Type.IsEnum && depth < 6) Walk(f.Type, off, prefix + Clean(f.Name) + ".", o, depth + 1);
            else o.Add(new(prefix + Clean(f.Name), off, f.Size, false));
        }
    }
    static string Clean(string s) => s == null ? "?" : s.StartsWith('<') && s.Contains('>') ? s[1..s.IndexOf('>')] : s;
    public TInfo(ClrType t)
    {
        T = t; Name = (t.Name ?? "?").Replace("System.Collections.Generic.", "").Replace("TsSharp.", ""); IsArray = t.IsArray;
        for (var b = t; b != null; b = b.BaseType) if (b.Name == "TsSharp.Ast.Node") IsNode = true;
        if (IsArray)
        {
            ElemSize = t.ComponentSize; var ct = t.ComponentType;
            if (t.ContainsPointers) { HasRefs = true; if (ct == null || ct.IsObjectReference) ElemRefs = [0]; else { var l = new List<FI>(); Walk(ct, 0, "", l, 0); ElemRefs = l.Where(x => x.IsRef).Select(x => x.Off).ToArray(); } }
        }
        else if (Name != "System.String")
        {
            var l = new List<FI>(); Walk(t, 8, "", l, 0); Fields = l.OrderBy(x => x.Off).ToArray(); RefOffs = l.Where(x => x.IsRef).Select(x => x.Off).ToArray(); HasRefs = RefOffs.Length > 0;
            int O(string nm) => Fields.Where(f => f.Name == nm).Select(f => f.Off).FirstOrDefault();
            if (Name.StartsWith("List<")) { ListSizeOff = O("_size"); ListItemsOff = O("_items"); }
            if (Name.StartsWith("Dictionary<") || Name.StartsWith("HashSet<")) { DictCountOff = O("_count"); DictEntriesOff = O("_entries"); }
        }
    }
}
namespace System.IO.Hashing { static class XxHash128Shim { public static UInt128 Hash(ReadOnlySpan<byte> b) { ulong a = 14695981039346656037, c = 0x9E3779B97F4A7C15; var u = MemoryMarshal.Cast<byte, ulong>(b); foreach (var x in u) { a = (a ^ x) * 0x9FB21C651E98DF25; a ^= a >> 32; c = (c + x) * 0xD6E8FEB86659FD93; c ^= c >> 29; } for (int i = u.Length * 8; i < b.Length; i++) { a = (a ^ b[i]) * 1099511628211; c = (c + b[i]) * 0xD6E8FEB86659FD93; c ^= c >> 29; } return new UInt128(a ^ (ulong)b.Length, c); } } }
