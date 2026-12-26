// Handles: references to objects that the runtime holds outside of the heap. Static fields, GCHandle, WeakReference and
// ConditionalWeakTable are built on them.
#pragma once
#include "heap.h"

/// The runtime reads the object of a handle directly, so that must come first.
struct Handle {
    Object* object;
    void* extra; // the dependent object, or what the owner of the handle likes
    uint32_t type;
};

struct HandleTable final : IGCHandleManager {
    struct Store final : IGCHandleStore {
        void Uproot() override {}
        bool ContainsHandle(OBJECTHANDLE handle) override;
        OBJECTHANDLE CreateHandleOfType(Object* object, HandleType type) override;
        OBJECTHANDLE CreateHandleOfType(Object* object, HandleType type, int heapToAffinitizeTo) override;
        OBJECTHANDLE CreateHandleWithExtraInfo(Object* object, HandleType type, void* extra) override;
        OBJECTHANDLE CreateDependentHandle(Object* primary, Object* secondary) override;
        void operator delete(void*) {}
    } store;

    Handle* handles;                // reserved for as many as there can ever be
    std::atomic<uint64_t>* taken;   // one bit for each: it is in use
    uint64_t* full;                 // one bit for each word of taken: there is no zero in it
    uint64_t* touched;              // one bit for each chunk: it has memory
    uint32_t words;                 // of taken: behind them, all are zero
    uint32_t firstFree;             // of full: before it, all bits are ones
    uint32_t inUse;
    uint32_t chunks, chunksEnd;     // that have memory: how many, and where the last one ends
    uint32_t ofType[HNDTYPE_CROSSREFERENCE + 1]; // in use
    Lock lock;

    static constexpr uint32_t ChunkWords = 8, ChunkHandles = ChunkWords * 64;
    static constexpr size_t ChunkBytes = ChunkHandles * sizeof(Handle);
    static_assert(ChunkBytes == 3 * PageSize);

    OBJECTHANDLE create(Object* object, HandleType type, void* extra);
    /// Gives memory back if few handles are in use. During a collection.
    void trim();
    bool has(uint32_t type) const { return ofType[type] != 0; }

    /// Calls visit(Handle&) for each one in use. During a collection.
    template <typename Visit> void forEach(Visit visit) {
        for (uint32_t w = 0; w < words; w++) {
            for (uint64_t bits = taken[w].load(std::memory_order_acquire); bits; bits &= bits - 1) visit(handles[w * 64 + (uint32_t)__builtin_ctzll(bits)]);
        }
    }

    bool Initialize() override;
    void Shutdown() override {}
    IGCHandleStore* GetGlobalHandleStore() override { return &store; }
    IGCHandleStore* CreateHandleStore() override { return &store; }
    void DestroyHandleStore(IGCHandleStore*) override {}
    OBJECTHANDLE CreateGlobalHandleOfType(Object* object, HandleType type) override { return create(object, type, nullptr); }
    OBJECTHANDLE CreateDuplicateHandle(OBJECTHANDLE handle) override;
    void DestroyHandleOfType(OBJECTHANDLE handle, HandleType type) override;
    void DestroyHandleOfUnknownType(OBJECTHANDLE handle) override;
    void SetExtraInfoForHandle(OBJECTHANDLE handle, HandleType type, void* extra) override;
    void* GetExtraInfoFromHandle(OBJECTHANDLE handle) override;
    void StoreObjectInHandle(OBJECTHANDLE handle, Object* object) override;
    bool StoreObjectInHandleIfNull(OBJECTHANDLE handle, Object* object) override;
    void SetDependentHandleSecondary(OBJECTHANDLE handle, Object* object) override;
    Object* GetDependentHandleSecondary(OBJECTHANDLE handle) override;
    Object* InterlockedCompareExchangeObjectInHandle(OBJECTHANDLE handle, Object* object, Object* comparand) override;
    HandleType HandleFetchType(OBJECTHANDLE handle) override;
    void TraceRefCountedHandles(HANDLESCANPROC callback, uintptr_t param1, uintptr_t param2) override;
};
extern HandleTable handleTable;
