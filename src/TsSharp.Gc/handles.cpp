#include "handles.h"

HandleTable handleTable;

static uint32_t s_most;

static Handle* of(OBJECTHANDLE handle) { return (Handle*)handle; }

bool HandleTable::Initialize() {
    s_most = heap.isLimited ? 1u << 21 : 1u << 28;
    handles = (Handle*)reserve(s_most * sizeof(Handle), PageSize);
    return handles != nullptr;
}

// A thread that is in here has not reached a safe point, so no collection runs meanwhile, and the lock is never held during one.
OBJECTHANDLE HandleTable::create(Object* object, HandleType type, void* extra) {
    Locked locked(lock);
    Handle* handle;
    if (unused) {
        handle = &handles[unused - 1];
        unused = handle->next;
    } else {
        if (count == s_most) return nullptr;
        constexpr uint32_t Portion = 8192;
        if (NeedsCommit && count % Portion == 0 && !commit(handles + count, Portion * sizeof(Handle))) return nullptr;
        handle = &handles[count++];
    }
    handle->object = object;
    handle->extra = extra;
    handle->type = type;
    inUse++;
    // Handles that are freed by a finalizer are garbage, too. So they count.
    heap.sinceCollection.fetch_add(sizeof(Handle), std::memory_order_relaxed);
    return (OBJECTHANDLE)handle;
}

void HandleTable::DestroyHandleOfUnknownType(OBJECTHANDLE handle) {
    Locked locked(lock);
    Handle* h = of(handle);
    h->object = nullptr;
    h->extra = nullptr;
    h->type = Handle::Unused;
    h->next = unused;
    unused = (uint32_t)(h - handles) + 1;
    inUse--;
}

void HandleTable::trim() {
    Locked locked(lock); // Threads that are not in compiled code go on during a collection, and some free handles.
    constexpr uint32_t Few = 1 << 15; // 1 MB
    if (count < Few || inUse > count / 4) return;
    uint32_t last = count;
    while (last && handles[last - 1].type == Handle::Unused) last--;
    // The list of free ones begins anew, with the first at its head.
    unused = 0;
    for (uint32_t i = last; i-- > 0;) {
        if (handles[i].type != Handle::Unused) continue;
        handles[i].next = unused;
        unused = i + 1;
    }
    size_t from = (last * sizeof(Handle) + PageSize - 1) & ~(PageSize - 1), to = (count * sizeof(Handle) + PageSize - 1) & ~(PageSize - 1);
    release((uint8_t*)handles + from, to - from);
    count = last;
}

void HandleTable::DestroyHandleOfType(OBJECTHANDLE handle, HandleType) { DestroyHandleOfUnknownType(handle); }

OBJECTHANDLE HandleTable::CreateDuplicateHandle(OBJECTHANDLE handle) {
    return create(of(handle)->object, (HandleType)of(handle)->type, of(handle)->extra);
}

void HandleTable::SetExtraInfoForHandle(OBJECTHANDLE handle, HandleType, void* extra) { of(handle)->extra = extra; }
void* HandleTable::GetExtraInfoFromHandle(OBJECTHANDLE handle) { return of(handle)->extra; }

void HandleTable::StoreObjectInHandle(OBJECTHANDLE handle, Object* object) {
    __atomic_store_n(&of(handle)->object, object, __ATOMIC_RELEASE);
}

Object* HandleTable::InterlockedCompareExchangeObjectInHandle(OBJECTHANDLE handle, Object* object, Object* comparand) {
    __atomic_compare_exchange_n(&of(handle)->object, &comparand, object, false, __ATOMIC_ACQ_REL, __ATOMIC_ACQUIRE);
    return comparand; // what was there
}

bool HandleTable::StoreObjectInHandleIfNull(OBJECTHANDLE handle, Object* object) {
    return InterlockedCompareExchangeObjectInHandle(handle, object, nullptr) == nullptr;
}

void HandleTable::SetDependentHandleSecondary(OBJECTHANDLE handle, Object* object) {
    __atomic_store_n((Object**)&of(handle)->extra, object, __ATOMIC_RELEASE);
}

Object* HandleTable::GetDependentHandleSecondary(OBJECTHANDLE handle) { return (Object*)of(handle)->extra; }
HandleType HandleTable::HandleFetchType(OBJECTHANDLE handle) { return (HandleType)of(handle)->type; }

void HandleTable::TraceRefCountedHandles(HANDLESCANPROC callback, uintptr_t param1, uintptr_t param2) {
    forEach([&](Handle& handle) {
        if (handle.type == HNDTYPE_REFCOUNTED) callback(&handle.object, (uintptr_t*)&handle.extra, param1, param2);
    });
}

bool HandleTable::Store::ContainsHandle(OBJECTHANDLE handle) {
    return of(handle) >= handleTable.handles && of(handle) < handleTable.handles + handleTable.count;
}
OBJECTHANDLE HandleTable::Store::CreateHandleOfType(Object* object, HandleType type) { return handleTable.create(object, type, nullptr); }
OBJECTHANDLE HandleTable::Store::CreateHandleOfType(Object* object, HandleType type, int) { return handleTable.create(object, type, nullptr); }
OBJECTHANDLE HandleTable::Store::CreateHandleWithExtraInfo(Object* object, HandleType type, void* extra) { return handleTable.create(object, type, extra); }
OBJECTHANDLE HandleTable::Store::CreateDependentHandle(Object* primary, Object* secondary) { return handleTable.create(primary, HNDTYPE_DEPENDENT, secondary); }
