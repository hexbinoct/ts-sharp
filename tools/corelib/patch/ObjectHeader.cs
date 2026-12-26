// Replaces System.Threading.ObjectHeader of System.Private.CoreLib in programs whose objects have no header
// (docs/GC-RUNTIME.md). .NET keeps an object's identity hash code and its Monitor in the 4 bytes before the object. Here the
// collector never moves an object, so its address is as good an identity: the hash code is the address, and the collector has a
// table of Monitors by address (src/TsSharp.Gc/locks.cpp), from which it takes those of dead objects.
using System.Runtime;
using System.Runtime.CompilerServices;

namespace System.Threading
{
    internal static class ObjectHeader
    {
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

        public static void Release(object obj) => (FindLock(obj) ?? throw new SynchronizationLockException()).Exit();

        public static bool IsAcquired(object obj)
        {
            ArgumentNullException.ThrowIfNull(obj);
            Lock found = FindLock(obj);
            return found != null && found.IsHeldByCurrentThread;
        }

        // For .NET's SyncTable, which nothing calls any more.
        public static bool GetSyncEntryIndex(int header, out int index) => throw new NotSupportedException();
        public static unsafe void SetSyncEntryIndex(int* pHeader, int syncIndex) => throw new NotSupportedException();

        public static Lock GetLockObject(object o) => FindLock(o) ?? AddLock(o, new Lock());

        /// <summary>Null if nobody has ever locked the object.</summary>
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("*", "tsgcFindLock")]
        private static extern Lock FindLock(object o);

        /// <summary>Returns the lock that the object has from now on: another thread may have been faster.</summary>
        [MethodImpl(MethodImplOptions.InternalCall)]
        [RuntimeImport("*", "tsgcAddLock")]
        private static extern Lock AddLock(object o, Lock added);
    }
}

namespace System.Runtime
{
    // CoreLib has its own, which graft puts in the place of this one.
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class RuntimeImportAttribute(string library, string name) : Attribute
    {
        public string Library => library;
        public string Name => name;
    }
}
