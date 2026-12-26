// Handles: references to objects that the runtime holds outside of the heap. Static fields, GCHandle, WeakReference and
// ConditionalWeakTable are built on them.
#pragma once
#include "heap.h"

/// The runtime reads the object of a handle directly, so that must come first.
struct Handle {
    Object* object;
    void* extra; // the dependent object, or what the owner of the handle likes
    uint32_t type;
    uint32_t next; // in the list of free ones

    static constexpr uint32_t Unused = ~0u;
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

    Handle* handles;  // reserved for as many as there can ever be
    uint32_t count;   // that have been used
    uint32_t unused;  // the first free one + 1
    uint32_t inUse;
    Lock lock;

    OBJECTHANDLE create(Object* object, HandleType type, void* extra);
    /// Gives memory back if most handles are free. During a collection.
    void trim();

    /// Calls visit(Handle&) for each one in use. During a collection.
    template <typename Visit> void forEach(Visit visit) {
        for (uint32_t i = 0; i < count; i++) {
            if (handles[i].type != Handle::Unused) visit(handles[i]);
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
