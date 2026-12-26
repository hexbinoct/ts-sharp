#include "handles.h"

HandleTable handleTable;

static uint32_t s_most;
static uint32_t s_takenWords; // Windows: so many of them are committed

static Handle* of(OBJECTHANDLE handle) { return (Handle*)handle; }

bool HandleTable::Initialize() {
    s_most = heap.isLimited ? 1u << 21 : 1u << 28;
    handles = (Handle*)reserve(s_most * sizeof(Handle), PageSize);
    taken = (std::atomic<uint64_t>*)reserve(s_most / 8, PageSize);
    full = (uint64_t*)reserve(s_most / 64 / 8, PageSize);
    touched = (uint64_t*)reserve(s_most / ChunkHandles / 8, PageSize);
    return handles && taken && full && touched && commit(full, s_most / 64 / 8) && commit(touched, s_most / ChunkHandles / 8);
}

// A thread that is in here has not reached a safe point, so no collection runs meanwhile, and the lock is never held during one.
OBJECTHANDLE HandleTable::create(Object* object, HandleType type, void* extra) {
    Locked locked(lock);
    // The first free one, so that those in use stay together, and memory behind them can be given back.
    constexpr uint64_t All = ~(uint64_t)0;
    while (full[firstFree] == All) firstFree++;
    uint32_t word = firstFree * 64 + (uint32_t)__builtin_ctzll(~full[firstFree]);
    if (word >= s_most / 64 - 64) return nullptr; // The last word of full is never full, so the loop ends.
    if (NeedsCommit && word >= s_takenWords) {
        constexpr uint32_t Portion = 8192; // for half a million handles
        if (!commit(taken + s_takenWords, Portion * sizeof(uint64_t))) return nullptr;
        s_takenWords += Portion;
    }
    uint64_t bits = taken[word].load(std::memory_order_relaxed);
    if (!bits) {
        uint32_t chunk = word / ChunkWords;
        uint64_t bit = (uint64_t)1 << chunk % 64;
        if (!(touched[chunk / 64] & bit)) {
            if (!commit(handles + (size_t)chunk * ChunkHandles, ChunkBytes)) return nullptr;
            touched[chunk / 64] |= bit;
            chunks++;
            if (chunk >= chunksEnd) chunksEnd = chunk + 1;
        }
        if (word >= words) words = word + 1;
    }
    uint64_t bit = ~bits & (bits + 1);
    Handle* handle = &handles[word * 64 + (uint32_t)__builtin_ctzll(bit)];
    handle->object = object;
    handle->extra = extra;
    handle->type = type;
    taken[word].store(bits | bit, std::memory_order_release);
    if ((bits | bit) == All) full[word / 64] |= (uint64_t)1 << word % 64;
    inUse++;
    ofType[type]++;
    // Handles that are freed by a finalizer are garbage, too. So they count, and for more than their size: a collection takes about as long
    // for one as for this much of other garbage.
    heap.sinceCollection.fetch_add(128, std::memory_order_relaxed);
    return (OBJECTHANDLE)handle;
}

void HandleTable::DestroyHandleOfUnknownType(OBJECTHANDLE handle) {
    Locked locked(lock);
    Handle* h = of(handle);
    auto index = (uint32_t)(h - handles), word = index / 64;
    ofType[h->type]--;
    inUse--;
    h->object = nullptr;
    h->extra = nullptr;
    taken[word].store(taken[word].load(std::memory_order_relaxed) & ~((uint64_t)1 << index % 64), std::memory_order_release);
    full[word / 64] &= ~((uint64_t)1 << word % 64);
    if (word / 64 < firstFree) firstFree = word / 64;
}

void HandleTable::trim() {
    Locked locked(lock); // Threads that are not in compiled code go on during a collection, and some free handles.
    while (words && !taken[words - 1].load(std::memory_order_relaxed)) words--;
    constexpr uint32_t Few = 85; // 1 MB
    if (chunks < Few || inUse > (size_t)chunks * ChunkHandles / 4) return;
    auto isFree = [&](uint32_t chunk) {
        if (!(touched[chunk / 64] >> chunk % 64 & 1)) return false;
        uint64_t any = 0;
        for (uint32_t w = 0; w < ChunkWords; w++) any |= taken[chunk * ChunkWords + w].load(std::memory_order_relaxed);
        return !any;
    };
    uint32_t end = chunksEnd;
    chunksEnd = (words + ChunkWords - 1) / ChunkWords;
    for (uint32_t chunk = 0; chunk < end; chunk++) {
        uint32_t first = chunk;
        for (; chunk < end && isFree(chunk); chunk++) touched[chunk / 64] &= ~((uint64_t)1 << chunk % 64);
        if (chunk == first) continue;
        release(handles + (size_t)first * ChunkHandles, (chunk - first) * ChunkBytes);
        chunks -= chunk - first;
    }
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
    return of(handle) >= handleTable.handles && of(handle) < handleTable.handles + (size_t)handleTable.words * 64;
}
OBJECTHANDLE HandleTable::Store::CreateHandleOfType(Object* object, HandleType type) { return handleTable.create(object, type, nullptr); }
OBJECTHANDLE HandleTable::Store::CreateHandleOfType(Object* object, HandleType type, int) { return handleTable.create(object, type, nullptr); }
OBJECTHANDLE HandleTable::Store::CreateHandleWithExtraInfo(Object* object, HandleType type, void* extra) { return handleTable.create(object, type, extra); }
OBJECTHANDLE HandleTable::Store::CreateDependentHandle(Object* primary, Object* secondary) { return handleTable.create(primary, HNDTYPE_DEPENDENT, secondary); }
