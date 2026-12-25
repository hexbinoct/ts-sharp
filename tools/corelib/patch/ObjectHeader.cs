// Replaces System.Threading.ObjectHeader of System.Private.CoreLib in programs whose objects have no header
// (docs/GC-RUNTIME.md). .NET keeps an object's identity hash code and its Monitor in the 4 bytes before the object. Here the
// collector never moves an object, so its address is as good an identity: the hash code is the address, and Monitors are in
// a table by address.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace System.Threading;

internal static class ObjectHeader
{
    // Changed only under SyncTable.s_lock. Read without it.
    private static AddressLock[] s_buckets;
    private static int s_count;
    private static GCHandle[] s_unused;
    private static int s_unusedCount;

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

    public static Lock GetLockObject(object o) => Find(o) ?? Add(o);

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

    public static void Release(object obj) => (FindSurely(obj) ?? throw new SynchronizationLockException()).Exit();

    public static bool IsAcquired(object obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        Lock found = FindSurely(obj);
        return found != null && found.IsHeldByCurrentThread;
    }

    // For .NET's SyncTable, which nothing calls any more.
    public static bool GetSyncEntryIndex(int header, out int index) => throw new NotSupportedException();
    public static unsafe void SetSyncEntryIndex(int* pHeader, int syncIndex) => throw new NotSupportedException();

    /// <summary>
    /// For those who conclude something if there is no entry. (Without the second look, about one compilation in 40 did not release a
    /// lock, because the table was growing at that moment. Then it ended with an exception, or never.)
    /// </summary>
    private static Lock FindSurely(object o)
    {
        Lock found = Find(o);
        if (found != null)
        {
            return found;
        }
        SyncTable.s_lock.Enter();
        try
        {
            return Find(o);
        }
        finally
        {
            SyncTable.s_lock.Exit();
        }
    }

    /// <summary>Takes no lock. It can miss an entry while <see cref="Grow"/> hangs entries into other rows: ask again with the lock.</summary>
    private static Lock Find(object o)
    {
        AddressLock[] buckets = Volatile.Read(ref s_buckets);
        if (buckets == null)
        {
            return null;
        }
        nuint address = Address(o);
        for (AddressLock entry = Volatile.Read(ref buckets[Bucket(address, buckets)]); entry != null; entry = Volatile.Read(ref entry.Next))
        {
            if (entry.Address == address)
            {
                // Another object may have been here before, and its lock may still be held.
                if (entry.Owner.Target != o)
                {
                    return null;
                }
                Lock found = Volatile.Read(ref entry.Lock);
                // RemoveDead may have come in between, and the handle already belong to a new entry for the same object.
                return Volatile.Read(ref entry.Address) == address ? found : null;
            }
        }
        return null;
    }

    private static uint Bucket(nuint address, AddressLock[] buckets) => (uint)(address >> 3) & (uint)(buckets.Length - 1);

    private static Lock Add(object o)
    {
        SyncTable.s_lock.Enter();
        try
        {
            Lock found = Find(o);
            if (found != null)
            {
                return found;
            }
            AddressLock[] buckets = s_buckets ?? new AddressLock[256];
            if (s_count >= buckets.Length)
            {
                RemoveDead(buckets);
                if (s_count >= buckets.Length / 2)
                {
                    buckets = Grow(buckets);
                }
            }
            Volatile.Write(ref s_buckets, buckets);
            nuint address = Address(o);
            ref AddressLock bucket = ref buckets[Bucket(address, buckets)];
            for (AddressLock entry = bucket; entry != null; entry = entry.Next)
            {
                if (entry.Address == address) // of an object that is gone
                {
                    // First the lock: who finds the object here must not see the old one. (Between processors with a weaker order than x64,
                    // the second write would have to be a Volatile.Write, too.)
                    Volatile.Write(ref entry.Lock, new Lock());
                    entry.Owner.Target = o;
                    return entry.Lock;
                }
            }
            // An object that its finalizer brings back to life keeps its lock, as in .NET.
            GCHandle owner = s_unusedCount > 0 ? s_unused[--s_unusedCount] : GCHandle.Alloc(null, GCHandleType.WeakTrackResurrection);
            var added = new AddressLock { Address = address, Owner = owner, Lock = new Lock(), Next = bucket };
            added.Owner.Target = o;
            Volatile.Write(ref bucket, added);
            s_count++;
            return added.Lock;
        }
        finally
        {
            SyncTable.s_lock.Exit();
        }
    }

    /// <summary>
    /// Takes out what belongs to objects that are gone. Under the table's lock, but others may be at such an entry, for another object at
    /// the same address: so its Next stays, its Address tells them before the handle gets another object, and the handle is never freed,
    /// since <see cref="GCHandle.Target"/> throws after that.
    /// </summary>
    private static void RemoveDead(AddressLock[] buckets)
    {
        if (s_unused == null || s_unused.Length < s_unusedCount + s_count)
        {
            Array.Resize(ref s_unused, s_unusedCount + s_count);
        }
        for (int i = 0; i < buckets.Length; i++)
        {
            ref AddressLock place = ref buckets[i];
            while (place != null)
            {
                AddressLock entry = place;
                if (entry.Owner.Target != null)
                {
                    place = ref entry.Next;
                    continue;
                }
                Volatile.Write(ref entry.Address, 0);
                Volatile.Write(ref place, entry.Next);
                s_unused[s_unusedCount++] = entry.Owner;
                s_count--;
            }
        }
    }

    private static AddressLock[] Grow(AddressLock[] old)
    {
        var buckets = new AddressLock[old.Length * 2];
        foreach (AddressLock head in old)
        {
            for (AddressLock entry = head; entry != null;)
            {
                AddressLock next = entry.Next;
                ref AddressLock bucket = ref buckets[Bucket(entry.Address, buckets)];
                Volatile.Write(ref entry.Next, bucket);
                bucket = entry;
                entry = next;
            }
        }
        return buckets;
    }
}

internal sealed class AddressLock
{
    public nuint Address;
    public GCHandle Owner;
    public Lock Lock;
    public AddressLock Next;
}

/// <summary>This class is not copied. It says what the one of the same name in CoreLib has.</summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class StubAttribute : Attribute;

[Stub]
internal static class SyncTable
{
    /// <summary>
    /// Made at start-up. Waiting for it is "trivial": Thread.Interrupt does not end it. Any other Lock would now and then make Monitor.Exit
    /// throw a ThreadInterruptedException, and leave the Monitor locked.
    /// </summary>
    internal static readonly Lock s_lock = null;
}
