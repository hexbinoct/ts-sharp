// Replaces System.Threading.ObjectHeader of System.Private.CoreLib in programs whose objects have no header
// (docs/GC-RUNTIME.md). .NET keeps an object's identity hash code and its Monitor in the 4 bytes before the object. Here the
// collector never moves an object, so its address is as good an identity: the hash code is the address, and Monitors are in
// a table by address.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace System.Threading;

internal static class ObjectHeader
{
    private const int PartCount = 64;
    private const int FirstSize = 8;

    // Made when the first lock is taken, and not by a static constructor: running one can need locks itself.
    private static LockTablePart[] s_parts;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static nuint Address(object o) => Unsafe.As<object, nuint>(ref o);

    /// <summary>
    /// 0 for null, and only for null: ConditionalWeakTable takes 0 for "has never been asked for its hash code", and does not look any
    /// further. The address alone is not enough, since an object can begin at a multiple of 16 GB.
    /// </summary>
    public static int GetHashCode(object o)
    {
        nuint address = Address(o);
        return address == 0 ? 0 : (int)(address >> 3) & 0x3FFFFFFF | 0x40000000;
    }

    public static int TryGetHashCode(object o) => GetHashCode(o);

    public static bool TryAcquireThinLock(object obj, int millisecondsTimeout)
    {
        ArgumentNullException.ThrowIfNull(obj);
        return GetLockObject(obj).TryEnter(millisecondsTimeout);
    }

    public static void AcquireThinLock(object obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        GetLockObject(obj).Enter();
    }

    public static void Release(object obj) => (Find(obj) ?? throw new SynchronizationLockException()).Exit();

    public static bool IsAcquired(object obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        Lock found = Find(obj);
        return found != null && found.IsHeldByCurrentThread;
    }

    // For .NET's SyncTable, which nothing calls any more.
    public static bool GetSyncEntryIndex(int header, out int index) => throw new NotSupportedException();
    public static unsafe void SetSyncEntryIndex(int* pHeader, int syncIndex) => throw new NotSupportedException();

    // ---- The table. In 64 parts, each with a lock of its own, so that threads seldom meet. Nothing reads or changes a part without
    // its lock. (The first version did read without: a look missed entries that were being moved, and a lock was not released.)
    //
    // While a part is locked, nothing is allocated or freed, and nothing is called that could take another lock or throw.

    private static uint Hash(nuint address) => (uint)((ulong)(address >> 3) * 0x9E3779B97F4A7C15 >> 32);

    private static ref LockTablePart PartOf(uint hash)
    {
        LockTablePart[] parts = Volatile.Read(ref s_parts);
        if (parts == null)
        {
            parts = new LockTablePart[PartCount];
            parts = Interlocked.CompareExchange(ref s_parts, parts, null) ?? parts;
        }
        return ref parts[hash % PartCount];
    }

    private static uint Bucket(uint hash, LockTableEntry[] buckets) => hash / PartCount & (uint)(buckets.Length - 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Take(ref LockTablePart part)
    {
        if (Interlocked.CompareExchange(ref part.IsTaken, 1, 0) != 0)
        {
            Wait(ref part);
        }
    }

    /// <summary>
    /// A collection can stop the thread that has the part. That is no problem for those that wait here, since they can be stopped, too.
    /// Unlike other ways to wait, these cannot be interrupted: Monitor.Exit must not throw because of Thread.Interrupt.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Wait(ref LockTablePart part)
    {
        for (int i = 0; ; i++)
        {
            if (i < 6)
            {
                Thread.SpinWait(1 << i);
            }
            else
            {
                Thread.Yield();
            }
            if (Volatile.Read(ref part.IsTaken) == 0 && Interlocked.CompareExchange(ref part.IsTaken, 1, 0) == 0)
            {
                return;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Leave(ref LockTablePart part) => Volatile.Write(ref part.IsTaken, 0);

    /// <summary>The part is locked. Is there a lock of this object? Another object, now dead, can have been at its address.</summary>
    private static Lock Find(ref LockTablePart part, uint hash, object o)
    {
        LockTableEntry[] buckets = part.Buckets;
        if (buckets == null)
        {
            return null;
        }
        nuint address = Address(o);
        for (LockTableEntry entry = buckets[Bucket(hash, buckets)]; entry != null; entry = entry.Next)
        {
            if (entry.Address == address && entry.Owner.Target == o)
            {
                return entry.Lock;
            }
        }
        return null;
    }

    private static Lock Find(object o)
    {
        uint hash = Hash(Address(o));
        ref LockTablePart part = ref PartOf(hash);
        Take(ref part);
        Lock found = Find(ref part, hash, o);
        Leave(ref part);
        return found;
    }

    public static Lock GetLockObject(object o) => Find(o) ?? Add(o);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Lock Add(object o)
    {
        nuint address = Address(o);
        uint hash = Hash(address);
        ref LockTablePart part = ref PartOf(hash);
        // The handle does not keep the object alive, but the finalizer may bring it back to life: then it has its lock, as in .NET.
        var added = new LockTableEntry { Address = address, Lock = new Lock(), Owner = GCHandle.Alloc(o, GCHandleType.WeakTrackResurrection) };
        LockTableEntry[] larger = null;
        while (true)
        {
            Take(ref part);
            Lock found = Find(ref part, hash, o); // Somebody else may have been faster.
            LockTableEntry dead = null;
            int needed = 0;
            if (found == null)
            {
                int size = part.Buckets == null ? 0 : part.Buckets.Length;
                if (part.Count >= size)
                {
                    dead = RemoveDead(ref part);
                    if (part.Count >= size / 2)
                    {
                        needed = size == 0 ? FirstSize : size * 2;
                        if (larger != null && larger.Length >= needed)
                        {
                            Move(ref part, larger);
                            larger = null;
                            needed = 0;
                        }
                    }
                }
                if (needed == 0)
                {
                    ref LockTableEntry bucket = ref part.Buckets[Bucket(hash, part.Buckets)];
                    added.Next = bucket;
                    bucket = added;
                    part.Count++;
                }
            }
            Leave(ref part);

            for (; dead != null; dead = dead.Next)
            {
                dead.Owner.Free();
            }
            if (found != null)
            {
                added.Owner.Free();
                return found;
            }
            if (needed == 0)
            {
                return added.Lock;
            }
            larger = new LockTableEntry[needed];
        }
    }

    /// <summary>
    /// Takes out the entries of objects that are gone, and returns them as a list. A lock that is still held does not matter: the handle is
    /// null when nobody can get at the object any more, and nobody can release a lock without the object.
    /// </summary>
    private static LockTableEntry RemoveDead(ref LockTablePart part)
    {
        LockTableEntry dead = null;
        LockTableEntry[] buckets = part.Buckets;
        for (int i = 0; buckets != null && i < buckets.Length; i++)
        {
            LockTableEntry kept = null;
            for (LockTableEntry entry = buckets[i]; entry != null;)
            {
                LockTableEntry next = entry.Next;
                if (entry.Owner.Target != null)
                {
                    entry.Next = kept;
                    kept = entry;
                }
                else
                {
                    entry.Next = dead;
                    dead = entry;
                    part.Count--;
                }
                entry = next;
            }
            buckets[i] = kept;
        }
        return dead;
    }

    private static void Move(ref LockTablePart part, LockTableEntry[] larger)
    {
        LockTableEntry[] buckets = part.Buckets;
        for (int i = 0; buckets != null && i < buckets.Length; i++)
        {
            for (LockTableEntry entry = buckets[i]; entry != null;)
            {
                LockTableEntry next = entry.Next;
                ref LockTableEntry bucket = ref larger[Bucket(Hash(entry.Address), larger)];
                entry.Next = bucket;
                bucket = entry;
                entry = next;
            }
        }
        part.Buckets = larger;
    }
}

internal sealed class LockTableEntry
{
    public nuint Address;
    public GCHandle Owner;
    public Lock Lock;
    public LockTableEntry Next;
}

internal struct LockTablePart
{
    public int IsTaken;
    public int Count;
    public LockTableEntry[] Buckets;
    // So that threads which use different parts do not write to the same cache line.
    private long _unused1, _unused2, _unused3, _unused4, _unused5, _unused6;
}
