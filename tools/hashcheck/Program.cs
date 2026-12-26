// Collision and distribution tests for the keyBuilder hash of wip/span-checker-clean (a4c909b), copied verbatim
// (mix/fold/write*), against xxh3-128 over Go's byte encoding of the same keys. writeString is the checker's of today;
// `attack` uses the old one.
//
//   dotnet run --project tools/hashcheck -c Release -- pairs,triples,index,runs,perms,structure,template,tuples [cap]
//   dotnet run --project tools/hashcheck -c Release -- attack 15
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using TsSharp.Core;

// ---------- the hash under review (copied) ----------
struct KB
{
    const ulong byteTag = 1UL << 62;
    const ulong uint32Tag = 1UL << 61;
    public ulong hi, lo;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void mix(ulong word)
    {
        hi = fold(hi ^ word ^ 0xa0761d6478bd642fUL, 0xe7037ed1a0b428dbUL);
        lo = fold(lo + word + 0x8ebc6af09c88c6e3UL, 0x589965cc75374cc3UL);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong fold(ulong x, ulong y) { var high = Math.BigMul(x, y, out var low); return high ^ low; }
    public void writeByte(byte c) => mix(byteTag | c);
    // As in the checker since the review: the characters go through xxh3 first.
    public void writeString(ReadOnlySpan<char> s)
    {
        var d = Xxh3.Hash128(MemoryMarshal.AsBytes(s));
        writeInt(s.Length); mix(d.Hi); mix(d.Lo);
    }
    // The checker's writeString at a4c909b, which finding 1 of the review breaks (see Attack).
    public void writeStringA4c909b(ReadOnlySpan<char> s)
    {
        writeInt(s.Length);
        var chars = MemoryMarshal.AsBytes(s);
        for (; chars.Length >= 8; chars = chars[8..]) mix(MemoryMarshal.Read<ulong>(chars));
        ulong rest = 0;
        chars.CopyTo(MemoryMarshal.AsBytes(new Span<ulong>(ref rest)));
        mix(rest);
    }
    public void writeUint32(uint v) => mix(uint32Tag | v);
    public void writeUint64(ulong v) => mix(v);
    public void writeInt(int v) => writeUint64((ulong)(long)v);
    public void writeType(uint id) => writeUint32(id);
    public void writeTypes(ReadOnlySpan<uint> ids)
    {
        writeInt(ids.Length);
        var i = 0;
        for (; i + 1 < ids.Length; i += 2) mix(ids[i] | (ulong)ids[i + 1] << 32);
        if (i < ids.Length) mix(ids[i]);
    }
}

// ---------- Go's byte encoding, for xxh3 ----------
ref struct GB
{
    public Span<byte> buf; public int n;
    public void writeByte(byte c) => buf[n++] = c;
    public void writeUint32(uint v) { BinaryPrimitives.WriteUInt32LittleEndian(buf[n..], v); n += 4; }
    public void writeUint64(ulong v) { BinaryPrimitives.WriteUInt64LittleEndian(buf[n..], v); n += 8; }
    public void writeInt(int v) => writeUint64((ulong)(long)v);
    public void writeType(uint id) => writeUint32(id);
    public void writeTypes(scoped ReadOnlySpan<uint> ids) { writeInt(ids.Length); foreach (var i in ids) writeUint32(i); }
    public void writeString(string s) { n += Encoding.UTF8.GetBytes(s, buf[n..]); }
}

static class P
{
    // Each family writes key number i into both a KB and (if wanted) a GB.
    interface IFam { long Count { get; } void Write(long i, ref KB k, ref GB g, bool go); }

    // ---- families ----
    sealed class Pairs : IFam // writeTypes([a,b]), ids 1..11585
    {
        const int R = 11585; public long Count => (long)R * R;
        public void Write(long i, ref KB k, ref GB g, bool go)
        {
            Span<uint> t = stackalloc uint[2]; t[0] = (uint)(i / R + 1); t[1] = (uint)(i % R + 1);
            k.writeTypes(t); k.writeByte(0); if (go) { g.writeTypes(t); g.writeByte(0); }
        }
    }
    sealed class Triples : IFam // writeTypes([a,b,c]) ids 1..512, + alias none
    {
        public long Count => 512L * 512 * 512;
        public void Write(long i, ref KB k, ref GB g, bool go)
        {
            Span<uint> t = stackalloc uint[3]; t[0] = (uint)(i >> 18) + 1; t[1] = (uint)((i >> 9) & 511) + 1; t[2] = (uint)(i & 511) + 1;
            k.writeTypes(t); k.writeByte(0); if (go) { g.writeTypes(t); g.writeByte(0); }
        }
    }
    sealed class IndexAccess : IFam // writeType(o) writeType(ix) writeUint32(flags 0..7) writeByte(0)
    {
        public long Count => 4096L * 4096 * 8;
        public void Write(long i, ref KB k, ref GB g, bool go)
        {
            uint o = (uint)(i >> 15) + 1, x = (uint)((i >> 3) & 4095) + 1, f = (uint)(i & 7);
            k.writeType(o); k.writeType(x); k.writeUint32(f); k.writeByte(0);
            if (go) { g.writeType(o); g.writeType(x); g.writeUint32(f); g.writeByte(0); }
        }
    }
    // consecutive runs [s..s+L-1], and the same with one element changed by +1, +2, +32768 (2^15). Not for L = 1: [s] + 1
    // is the run [s+1], and a key that is in the family twice collides in any hash.
    sealed class RunsOneOff : IFam
    {
        const int S = 1 << 17; static readonly int[] offs; static readonly int per;
        static RunsOneOff() { var l = new List<int>(); for (int L = 1; L <= 16; L++) for (int v = 0; v < (L == 1 ? 1 : 1 + 3 * L); v++) l.Add(L << 8 | v); offs = l.ToArray(); per = offs.Length; }
        public long Count => (long)S * per;
        public void Write(long i, ref KB k, ref GB g, bool go)
        {
            uint s = (uint)(i / per) + 1; int c = offs[i % per]; int L = c >> 8, v = c & 255;
            Span<uint> t = stackalloc uint[L];
            for (int j = 0; j < L; j++) t[j] = s + (uint)j;
            if (v > 0) { int p = (v - 1) / 3, d = (v - 1) % 3; t[p] += d == 0 ? 1u : d == 1 ? 2u : 32768u; }
            k.writeTypes(t); k.writeByte(0); if (go) { g.writeTypes(t); g.writeByte(0); }
        }
    }
    sealed class Perms : IFam // all permutations of 11 consecutive ids, 3 bases
    {
        const long F = 39916800; static readonly uint[] bases = { 1, 1000, 77777 };
        public long Count => 3 * F;
        public void Write(long i, ref KB k, ref GB g, bool go)
        {
            uint b = bases[i / F]; long r = i % F;
            Span<uint> pool = stackalloc uint[11]; for (int j = 0; j < 11; j++) pool[j] = b + (uint)j;
            Span<uint> t = stackalloc uint[11]; int n = 11; long f = 3628800;
            for (int j = 0; j < 11; j++) { int q = (int)(r / f); r %= f; t[j] = pool[q]; for (int m = q; m < n - 1; m++) pool[m] = pool[m + 1]; n--; if (n > 0) f /= n; }
            k.writeTypes(t); k.writeByte(0); if (go) { g.writeTypes(t); g.writeByte(0); }
        }
    }
    // a base list from i (length 1..6, small ids), in 8 forms: itself, +[0], +[0,0], [0]+l, shifted by 24,
    // instantiation key with the list split between type arguments and alias arguments at k (2 forms), union with '|' origin.
    // Each key is in the family once: the shift takes the ids after the first out of the range of the base lists (a list
    // of one is shifted to [b0, 24]), and the two splits differ.
    sealed class Structure : IFam
    {
        public long Count => (1L << 24) * 8;
        public void Write(long i, ref KB k, ref GB g, bool go)
        {
            long n = i >> 3; int form = (int)(i & 7); int L = (int)(n % 6) + 1; long m = n / 6;
            Span<uint> b = stackalloc uint[8]; for (int j = 0; j < L; j++) { b[j] = (uint)(m % 23) + 1; m /= 23; } // ids 1..23, sparse
            b[0] += (uint)(m * 23); // rest of n goes into the first id
            Span<uint> t = stackalloc uint[10]; int tl = L;
            switch (form)
            {
                case 0: b[..L].CopyTo(t); break;
                case 1: b[..L].CopyTo(t); t[L] = 0; tl = L + 1; break;
                case 2: b[..L].CopyTo(t); t[L] = 0; t[L + 1] = 0; tl = L + 2; break;
                case 3: t[0] = 0; b[..L].CopyTo(t[1..]); tl = L + 1; break;
                case 4: if (L == 1) { t[0] = b[0]; t[1] = 24; tl = 2; } else { for (int j = 0; j < L; j++) t[j] = b[j] + 24; } break;
                case 5: case 6:
                    { int split = form == 5 ? L / 2 : L / 2 + 1; // getTypeInstantiationKey(args, alias(sym=7, aliasArgs))
                        k.writeTypes(b[..split]); k.writeByte(1); k.writeUint64(7); k.writeTypes(b[split..L]);
                        if (go) { g.writeTypes(b[..split]); g.writeByte(1); g.writeUint64(7); g.writeTypes(b[split..L]); }
                        return; }
                case 7: k.writeByte((byte)'|'); k.writeTypes(b[..L]); k.writeByte(0); if (go) { g.writeByte((byte)'|'); g.writeTypes(b[..L]); g.writeByte(0); } return;
            }
            k.writeTypes(t[..tl]); k.writeByte(0); if (go) { g.writeTypes(t[..tl]); g.writeByte(0); }
        }
    }
    // template literal keys: 1 or 2 holes with ids 1..32, texts from a counter in [a-z0-9_]
    sealed class Template : IFam
    {
        public long Count => 1L << 27;
        static string txt(ref long m, int len) { const string a = "abcdefghijklmnopqrstuvwxyz0123456789_-"; var c = new char[len]; for (int j = 0; j < len; j++) { c[j] = a[(int)(m % 38)]; m /= 38; } return new string(c); }
        public void Write(long i, ref KB k, ref GB g, bool go)
        {
            long m = i; int holes = (int)(m & 1) + 1; m >>= 1;
            Span<uint> t = stackalloc uint[2]; for (int j = 0; j < holes; j++) { t[j] = (uint)(m & 31) + 1; m >>= 5; }
            var texts = new string[holes + 1];
            for (int j = 0; j <= holes; j++) { int len = (int)(m % 6); m /= 6; texts[j] = txt(ref m, len); }
            if (m > 0) texts[holes] += "#" + m.ToString();
            k.writeTypes(t[..holes]); foreach (var s in texts) k.writeString(s);
            if (go) { g.writeTypes(t[..holes]); g.writeByte((byte)'|'); foreach (var s in texts) g.writeInt(Encoding.UTF8.GetByteCount(s)); g.writeByte((byte)'|'); foreach (var s in texts) g.writeString(s); }
        }
    }
    sealed class Tuples : IFam // element flag sequences of length 1..13, readonly or not
    {
        static readonly long[] start;
        static Tuples() { start = new long[15]; long s = 0; for (int L = 1; L <= 13; L++) { start[L] = s; s += 2L << (2 * L); } start[14] = s; }
        public long Count => start[14];
        public void Write(long i, ref KB k, ref GB g, bool go)
        {
            int L = 1; while (start[L + 1] <= i) L++; long r = i - start[L]; bool ro = (r & 1) != 0; r >>= 1;
            ReadOnlySpan<byte> fl = "#?.*"u8;
            for (int j = 0; j < L; j++) { var c = fl[(int)(r & 3)]; r >>= 2; k.writeByte(c); if (go) g.writeByte(c); }
            if (ro) { k.writeByte((byte)'!'); if (go) g.writeByte((byte)'!'); }
        }
    }

    static IFam Fam(string n) => n switch
    {
        "pairs" => new Pairs(), "triples" => new Triples(), "index" => new IndexAccess(), "runs" => new RunsOneOff(),
        "perms" => new Perms(), "structure" => new Structure(), "template" => new Template(), "tuples" => new Tuples(),
        _ => throw new ArgumentException(n)
    };

    static long pairsOfDups(ulong[] a, int len)
    {
        Array.Sort(a, 0, len); long c = 0; long run = 1;
        for (int i = 1; i < len; i++) { if (a[i] == a[i - 1]) run++; else { c += run * (run - 1) / 2; run = 1; } }
        return c + run * (run - 1) / 2;
    }

    static void RunFamily(string name, long cap)
    {
        var f = Fam(name); long n = Math.Min(f.Count, cap); var sw = Stopwatch.StartNew();
        var hi = new ulong[n]; var lo = new ulong[n];
        const int W = 1 << 24; int w = (int)Math.Min(n, W);
        var xh = new ulong[w]; var xl = new ulong[w];
        long step = Math.Max(1, n / w); // window sample: every step-th key
        Parallel.For(0, 2, new ParallelOptions { MaxDegreeOfParallelism = 2 }, part =>
        {
            Span<byte> buf = stackalloc byte[512];
            long a = n * part / 2, b = n * (part + 1) / 2;
            for (long i = a; i < b; i++)
            {
                var k = new KB(); var g = new GB { buf = buf };
                bool go = i % step == 0 && i / step < w;
                f.Write(i, ref k, ref g, go);
                hi[i] = k.hi; lo[i] = k.lo;
                if (go) { var u = Xxh3.Hash128(buf[..g.n]); xh[i / step] = u.Hi; xl[i / step] = u.Lo; }
            }
        });
        var tgen = sw.Elapsed.TotalSeconds;
        // windows on the sample (new hash and xxh3), 40 bits each; expected n(n-1)/2/2^40
        var sh = new ulong[w]; var sl = new ulong[w];
        for (long j = 0; j < w; j++) { sh[j] = hi[j * step]; sl[j] = lo[j * step]; }
        double exp = (double)w * (w - 1) / 2 / Math.Pow(2, 40);
        var tmp = new ulong[w];
        string win(ulong[] H, ulong[] Lw)
        {
            var sb = new StringBuilder();
            (string, Func<int, ulong>)[] ws = {
                ("hi[0,40)", j => H[j] & 0xFFFFFFFFFF), ("hi[24,64)", j => H[j] >> 24), ("lo[0,40)", j => Lw[j] & 0xFFFFFFFFFF), ("lo[24,64)", j => Lw[j] >> 24),
                ("hi20|lo20", j => (H[j] & 0xFFFFF) << 20 | (Lw[j] & 0xFFFFF)), ("hiTop20|loTop20", j => (H[j] >> 44) << 20 | (Lw[j] >> 44)),
                ("(hi^lo)[0,40)", j => (H[j] ^ Lw[j]) & 0xFFFFFFFFFF),
                ("tableIndex24", j => (((Lw[j] ^ H[j]) * 0x9e3779b97f4a7c15UL) >> 32) & 0xFFFFFF) };
            foreach (var (nm, sel) in ws)
            {
                for (int j = 0; j < w; j++) tmp[j] = sel(j);
                long c = pairsOfDups(tmp, w);
                double e = nm == "tableIndex24" ? (double)w * (w - 1) / 2 / Math.Pow(2, 24) : exp;
                sb.Append($" {nm}={c}({(c - e) / Math.Sqrt(e):+0.0;-0.0}sd)");
            }
            return sb.ToString();
        }
        Console.WriteLine($"{name}: {n:N0} keys, gen {tgen:F1}s; window sample {w:N0} (every {step}), expected per 40-bit window {exp:F1}");
        Console.WriteLine($"  new :{win(sh, sl)}");
        Console.WriteLine($"  xxh3:{win(xh, xl)}");
        sh = sl = xh = xl = tmp = null;
        // full 64-bit halves and 128 bits over all n keys
        Array.Sort(hi, lo); long hiC = 0, fullC = 0;
        for (long i = 1; i < n; i++) if (hi[i] == hi[i - 1]) { hiC++; for (long j = i - 1; j >= 0 && hi[j] == hi[i]; j--) if (lo[j] == lo[i]) fullC++; }
        Array.Sort(lo); long loC = 0; for (long i = 1; i < n; i++) if (lo[i] == lo[i - 1]) loC++;
        double e64 = (double)n * (n - 1) / 2 / Math.Pow(2, 64);
        Console.WriteLine($"  all {n:N0}: hi64 dup pairs={hiC} lo64 dup pairs={loC} full128={fullC} (expected per half {e64:E2}); total {sw.Elapsed.TotalSeconds:F1}s");
    }

    // ---- crafted collision: one 8-char template text, word1 varied, word2 solved ----
    static void Attack(int bits)
    {
        uint holeId = 15; int M = 1 << bits;
        KB prefix = new KB(); prefix.writeTypes(new uint[] { holeId }); prefix.writeStringA4c909b(""); prefix.mix(8); // writeString(8 chars): len, then words
        var H = new ulong[M]; var L = new ulong[M]; var W1 = new ulong[M];
        for (int i = 0; i < M; i++) { var k = prefix; ulong w1 = 0x0061006100610061UL + (ulong)i; k.mix(w1); H[i] = k.hi; L[i] = k.lo; W1[i] = w1; }
        int found = 0; var sw = Stopwatch.StartNew();
        for (int i = 0; i < M && found < 3; i++) for (int j = i + 1; j < M; j++)
        {
            ulong dh = H[i] ^ H[j]; ulong d = L[i] - L[j]; // need w' ^ w = dh, w' - w = d (w for i, w' for j)
            ulong t = dh - d; if ((t & 1) != 0) continue;
            ulong x = t >> 1; // bits where w has 1 inside dh: sum = x (mod 2^63)
            foreach (var X in new[] { x, x | 1UL << 63 })
            {
                if ((X & ~dh) != 0) continue;
                ulong w = X, w2 = w ^ dh;
                var a = prefix; a.mix(W1[i]); a.mix(w); a.mix(0);
                var b = prefix; b.mix(W1[j]); b.mix(w2); b.mix(0);
                string s(ulong p, ulong q) { var c = new char[8]; for (int z = 0; z < 4; z++) { c[z] = (char)(p >> 16 * z); c[4 + z] = (char)(q >> 16 * z); } return string.Concat(Array.ConvertAll(c, ch => $"\\u{(int)ch:x4}")); }
                Console.WriteLine($"collision after {i}x{M} pairs ({sw.Elapsed.TotalSeconds:F1}s): hole id {holeId}, text1 A=\"{s(W1[i], w)}\" B=\"{s(W1[j], w2)}\" -> A=({a.hi:x16},{a.lo:x16}) B=({b.hi:x16},{b.lo:x16}) equal={a.hi == b.hi && a.lo == b.lo}");
                found++; break;
            }
        }
        Console.WriteLine($"attack: {found} found, {sw.Elapsed.TotalSeconds:F1}s");
    }

    static void Main(string[] args)
    {
        if (args[0] == "attack") { Attack(int.Parse(args[1])); return; }
        long cap = args.Length > 1 ? long.Parse(args[1]) : 1L << 27;
        foreach (var n in args[0].Split(',')) RunFamily(n, cap);
    }
}
