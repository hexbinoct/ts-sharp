// Replaces System.Threading.ObjectHeader of System.Private.CoreLib in programs whose objects have no header
// (docs/GC-RUNTIME.md). .NET keeps an object's identity hash code and its Monitor in the 4 bytes before the object. Here the
// collector never moves an object, so its address is as good an identity: the hash code is the address, and Monitors are in
// a table by address.
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace System.Threading;

internal static class ObjectHeader
{
    private static AddressLock[] s_buckets;
    private static Lock s_tableLock;
    private static int s_count;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static nuint Address(object o) => Unsafe.As<object, nuint>(ref o);

    public static int GetHashCode(object o) => (int)(Address(o) >> 3) & int.MaxValue;

    public static int TryGetHashCode(object o) => (int)(Address(o) >> 3) & int.MaxValue;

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

    /// <summary>Takes no lock. It can miss an entry while another thread changes the table; then <see cref="Add"/> finds it.</summary>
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
                return entry.Owner.Target == o ? Volatile.Read(ref entry.Lock) : null;
            }
        }
        return null;
    }

    private static uint Bucket(nuint address, AddressLock[] buckets) => (uint)(address >> 3) & (uint)(buckets.Length - 1);

    private static Lock Add(object o)
    {
        if (Volatile.Read(ref s_tableLock) == null)
        {
            Interlocked.CompareExchange(ref s_tableLock, new Lock(), null);
        }
        s_tableLock.Enter();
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
                buckets = Grow(buckets);
            }
            Volatile.Write(ref s_buckets, buckets);
            nuint address = Address(o);
            ref AddressLock bucket = ref buckets[Bucket(address, buckets)];
            for (AddressLock entry = bucket; entry != null; entry = entry.Next)
            {
                if (entry.Address == address) // of an object that is gone
                {
                    Volatile.Write(ref entry.Lock, new Lock());
                    entry.Owner.Target = o;
                    return entry.Lock;
                }
            }
            var added = new AddressLock { Address = address, Owner = GCHandle.Alloc(o, GCHandleType.Weak), Lock = new Lock(), Next = bucket };
            Volatile.Write(ref bucket, added);
            s_count++;
            return added.Lock;
        }
        finally
        {
            s_tableLock.Exit();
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
