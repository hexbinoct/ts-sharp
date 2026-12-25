// The smallest collector that .NET accepts: it hands out memory and never takes any back. For experiments with everything
// around a collector (docs/GC-RUNTIME.md), and the lower bound for the time of a real one.
//
// TSSHARP_NO_HEADERS: objects have no header (see alloc.S), so each takes 8 bytes less.
// TSSHARP_REFCOUNT: linked with refcount.cpp and refbarriers.S, which count references.
// Environment: TSSHARP_CENSUS=FILE writes at exit, for each type: address of its MethodTable, objects, bytes, references,
// array elements, base size, element size.
#include <assert.h>
#include <stddef.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <atomic>

#define FEATURE_NATIVEAOT 1 // pure virtual functions get a body, so that libstdc++ is not needed
#define DPTR(type) type*
#define __stdcall
#define CALLBACK
#define LIMITED_METHOD_CONTRACT
typedef int32_t HRESULT;
typedef uintptr_t TADDR;
#define S_OK 0
class Thread;
struct MethodTable { union { uint16_t componentSize; uint32_t flags; }; uint32_t baseSize; };
class Object { public: MethodTable* type; uint32_t length; };
typedef Object* PTR_Object;
typedef Object** PTR_PTR_Object;
typedef Object** PTR_UNCHECKED_OBJECTREF;
#include "../interface/gcinterface.h"
#ifdef TSSHARP_REFCOUNT
#include "refcount.h"
#endif

#ifdef TSSHARP_NO_HEADERS
static constexpr size_t Header = 8;
#else
static constexpr size_t Header = 0;
#endif

static constexpr size_t HeapSize = (size_t)1 << 38, ChunkSize = 64 << 10, MaxChunks = 1 << 20;
static uint8_t* heapStart;
static std::atomic<uint8_t*> frontier;
static std::atomic<size_t> chunkCount;
static struct Chunk { uint8_t* start; bool single; uint8_t* end; } chunks[MaxChunks];

static size_t sizeOf(Object* o) {
    size_t size = o->type->baseSize;
    if (o->type->flags & 0x80000000) size = (size + (size_t)o->length * o->type->componentSize + 7) & ~(size_t)7;
    return size - Header;
}

struct Slot { Object* object; void* extra; HandleType type; };
static Slot* slots;
static std::atomic<size_t> slotCount;

class Handles : public IGCHandleManager, public IGCHandleStore {
    static OBJECTHANDLE make(Object* o, HandleType type, void* extra = nullptr) {
        Slot* s = &slots[slotCount++];
        *s = { o, extra, type };
        return (OBJECTHANDLE)s;
    }
    static Slot* slot(OBJECTHANDLE h) { return (Slot*)h; }
public:
    void Uproot() override {}
    bool ContainsHandle(OBJECTHANDLE) override { return true; }
    OBJECTHANDLE CreateHandleOfType(Object* o, HandleType t) override { return make(o, t); }
    OBJECTHANDLE CreateHandleOfType(Object* o, HandleType t, int) override { return make(o, t); }
    OBJECTHANDLE CreateHandleWithExtraInfo(Object* o, HandleType t, void* extra) override { return make(o, t, extra); }
    OBJECTHANDLE CreateDependentHandle(Object* o, Object* second) override { return make(o, HNDTYPE_DEPENDENT, second); }
    bool Initialize() override { return true; }
    void Shutdown() override {}
    IGCHandleStore* GetGlobalHandleStore() override { return this; }
    IGCHandleStore* CreateHandleStore() override { return this; }
    void DestroyHandleStore(IGCHandleStore*) override {}
    OBJECTHANDLE CreateGlobalHandleOfType(Object* o, HandleType t) override { return make(o, t); }
    OBJECTHANDLE CreateDuplicateHandle(OBJECTHANDLE h) override { return make(slot(h)->object, slot(h)->type, slot(h)->extra); }
    void DestroyHandleOfType(OBJECTHANDLE h, HandleType) override { slot(h)->object = nullptr; }
    void DestroyHandleOfUnknownType(OBJECTHANDLE h) override { slot(h)->object = nullptr; }
    void SetExtraInfoForHandle(OBJECTHANDLE h, HandleType, void* extra) override { slot(h)->extra = extra; }
    void* GetExtraInfoFromHandle(OBJECTHANDLE h) override { return slot(h)->extra; }
    void StoreObjectInHandle(OBJECTHANDLE h, Object* o) override { slot(h)->object = o; }
    bool StoreObjectInHandleIfNull(OBJECTHANDLE h, Object* o) override {
        return InterlockedCompareExchangeObjectInHandle(h, o, nullptr) == nullptr;
    }
    void SetDependentHandleSecondary(OBJECTHANDLE h, Object* o) override { slot(h)->extra = o; }
    Object* GetDependentHandleSecondary(OBJECTHANDLE h) override { return (Object*)slot(h)->extra; }
    Object* InterlockedCompareExchangeObjectInHandle(OBJECTHANDLE h, Object* o, Object* expected) override {
        __atomic_compare_exchange_n(&slot(h)->object, &expected, o, false, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST);
        return expected;
    }
    HandleType HandleFetchType(OBJECTHANDLE h) override { return slot(h)->type; }
    void TraceRefCountedHandles(HANDLESCANPROC, uintptr_t, uintptr_t) override {}
};
static Handles handles;

class Epsilon : public IGCHeap {
public:
    HRESULT Initialize() override {
        if (heapStart) return S_OK; // GC_Initialize did it, since the barriers need the address
        heapStart = (uint8_t*)mmap(nullptr, HeapSize, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_NORESERVE, -1, 0);
        slots = (Slot*)mmap(nullptr, 1 << 30, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_NORESERVE, -1, 0);
        if (heapStart == MAP_FAILED || slots == MAP_FAILED) return -1;
        frontier = heapStart + 8;
        return S_OK;
    }

    // The first object of a chunk starts at the chunk, its header lies before it. So an object may use the memory up to 8
    // bytes before the next one; without headers all of it.
    Object* Alloc(gc_alloc_context* context, size_t size, uint32_t flags) override {
        // Finalizable objects keep the header: the runtime reads and writes a bit of it (FinalizerHelpers.cpp).
        bool own = size > ChunkSize / 8 || (flags & GC_ALLOC_FINALIZE);
        if (!own) size -= Header;
        if (!own && (size_t)(context->alloc_limit - context->alloc_ptr) < size) {
            uint8_t* chunk = take(ChunkSize, false);
            context->alloc_ptr = chunk;
            context->alloc_limit = chunk + ChunkSize;
            context->alloc_bytes += ChunkSize;
        }
        if (own) return (Object*)(take((size + 8 + 15) & ~(size_t)15, true) + 8);
        uint8_t* result = context->alloc_ptr;
        context->alloc_ptr += size;
        return (Object*)result;
    }

    static bool contains(void* p) { return p >= heapStart && p < frontier; }

    static uint8_t* take(size_t size, bool single) {
#ifdef TSSHARP_REFCOUNT
        if (RC == 6) size = (size + ChunkSize - 1) & ~(ChunkSize - 1); // whole regions belong to one thread
#endif
        uint8_t* chunk = frontier.fetch_add(size);
        size_t i = chunkCount++;
        if (i < MaxChunks) chunks[i] = { chunk, single, chunk + size };
#ifdef TSSHARP_REFCOUNT
        rcChunk(chunk, size);
#endif
        return chunk;
    }

    static void census() {
        const char* file = getenv("TSSHARP_CENSUS");
        if (!file) return;
        struct Row { MethodTable* type; size_t objects, bytes, references, elements; };
        static Row rows[1 << 16];
        for (size_t i = 0; i < chunkCount; i++) {
            uint8_t* p = chunks[i].start + (chunks[i].single ? 8 : 0);
            uint8_t* end = chunks[i].end;
            while (p + 8 < end && ((Object*)p)->type) {
                Object* o = (Object*)p;
                size_t h = ((uintptr_t)o->type >> 3) * 0x9E3779B97F4A7C15u >> 48;
                while (rows[h].type && rows[h].type != o->type) h = (h + 1) & 0xFFFF;
                Row& r = rows[h];
                r.type = o->type;
                r.objects++;
                r.bytes += sizeOf(o) + Header;
                if (o->type->flags & 0x80000000) r.elements += o->length;
                if (o->type->flags & 0x01000000) r.references += references(o);
                p += sizeOf(o);
                if (chunks[i].single) break;
            }
        }
        FILE* f = fopen(file, "w");
        fprintf(f, "# base %p heap %zu\n", (void*)&heapStart, (size_t)(frontier - heapStart));
        for (Row& r : rows)
            if (r.type)
                fprintf(f, "%p %zu %zu %zu %zu %u %u\n", (void*)r.type, r.objects, r.bytes, r.references, r.elements, r.type->baseSize,
                        r.type->flags & 0x80000000 ? r.type->componentSize : 0);
        fclose(f);
    }

#ifdef TSSHARP_REFCOUNT
    /// Calls visit(Object*) for each object.
    template <typename Visit> static void forEachObject(Visit visit) {
        for (size_t i = 0; i < chunkCount; i++) {
            uint8_t* p = chunks[i].start + (chunks[i].single ? 8 : 0);
            uint8_t* end = chunks[i].end;
            while (p + 8 < end && ((Object*)p)->type) {
                visit((Object*)p);
                if (chunks[i].single) break;
                p += sizeOf((Object*)p);
            }
        }
    }

    template <typename Visit> static void forEachReference(Object* o, Visit visit) {
        auto map = (ptrdiff_t*)o->type;
        ptrdiff_t series = map[-1];
        size_t size = sizeOf(o);
        if (series > 0) {
            for (ptrdiff_t i = 0; i < series; i++) {
                auto from = (Object**)((uint8_t*)o + map[-2 - 2 * i]);
                auto to = (Object**)((uint8_t*)from + map[-3 - 2 * i] + size);
                for (; from < to; from++) visit(*from);
            }
        } else {
            uint8_t* at = (uint8_t*)o + map[-2];
            uint8_t* end = (uint8_t*)o + size - 8;
            while (at < end) {
                for (ptrdiff_t i = 0; i > series; i--) {
                    auto item = (uint32_t*)&map[-3 + i];
                    for (uint32_t k = 0; k < item[0]; k++, at += 8) visit(*(Object**)at);
                    at += item[1];
                }
            }
        }
    }

    /// Takes the references that are in the heap from the counts: what is left are stores that no barrier has seen.
    static void compareCounts() {
#if RC == 8
        if (!getenv("TSSHARP_RC_SITES")) return;
        rcVisitObjects(rcCountSite);
        rcReport({});
        return;
#endif
        if (!getenv("TSSHARP_RC_STATS")) return;
        RcTotals t = {};
        auto count = [](Object* o) -> int32_t& { return ((int32_t*)o)[-2]; };
        forEachObject([&](Object* o) {
            size_t bytes = sizeOf(o);
            t.objects++, t.bytes += bytes;
            if (!count(o)) t.zero++, t.zeroBytes += bytes;
            if (!rcWasStored(o)) t.neverStored++, t.neverStoredBytes += bytes;
        });
        forEachObject([&](Object* o) {
            if (!(o->type->flags & 0x01000000)) return;
            forEachReference(o, [&](Object* to) { if (contains(to)) t.references++, count(to)--; });
        });
        forEachObject([&](Object* o) {
            if (int32_t n = count(o); n > 0) t.tooHigh++, t.tooHighBy += n;
            else if (n < 0) t.tooLow++, t.tooLowBy -= n;
        });
        rcReport(t);
    }
#endif

    static size_t references(Object* o) {
        ptrdiff_t* map = (ptrdiff_t*)o->type; // before the MethodTable: see gcdesc.h
        ptrdiff_t series = map[-1];
        size_t size = sizeOf(o) + Header, n = 0;
        if (series > 0) {
            for (ptrdiff_t i = 0; i < series; i++) n += (size + map[-3 - 2 * i]) / 8;
        } else {
            size_t each = 0; // an array of structs: how many references in one element
            for (ptrdiff_t i = 0; i > series; i--) each += ((uint32_t*)&map[-3 + i])[0];
            n = each * o->length;
        }
        return n;
    }

    bool IsValidSegmentSize(size_t) override { return true; }
    bool IsValidGen0MaxSize(size_t) override { return true; }
    size_t GetValidSegmentSize(bool) override { return HeapSize; }
    void SetReservedVMLimit(size_t) override {}
    void WaitUntilConcurrentGCComplete() override {}
    bool IsConcurrentGCInProgress() override { return false; }
    void TemporaryEnableConcurrentGC() override {}
    void TemporaryDisableConcurrentGC() override {}
    bool IsConcurrentGCEnabled() override { return false; }
    HRESULT WaitUntilConcurrentGCCompleteAsync(int) override { return S_OK; }
    size_t GetNumberOfFinalizable() override { return 0; }
    Object* GetNextFinalizable() override { return nullptr; }
    void GetMemoryInfo(uint64_t* high, uint64_t* available, uint64_t* load, uint64_t* heap, uint64_t* fragmentation, uint64_t* committed,
                       uint64_t* promoted, uint64_t* pinned, uint64_t* pending, uint64_t* index, uint32_t* generation, uint32_t* pause,
                       bool* compaction, bool* concurrent, uint64_t*, uint64_t*, int) override {
        *high = *available = (uint64_t)1 << 34;
        *load = *heap = *committed = frontier - heapStart;
        *fragmentation = *promoted = *pinned = *pending = *index = 0;
        *generation = *pause = 0;
        *compaction = *concurrent = false;
    }
    uint32_t GetMemoryLoad() override { return 0; }
    int GetGcLatencyMode() override { return 0; }
    int SetGcLatencyMode(int) override { return 0; }
    int GetLOHCompactionMode() override { return 0; }
    void SetLOHCompactionMode(int) override {}
    bool RegisterForFullGCNotification(uint32_t, uint32_t) override { return false; }
    bool CancelFullGCNotification() override { return false; }
    int WaitForFullGCApproach(int) override { return 0; }
    int WaitForFullGCComplete(int) override { return 0; }
    unsigned WhichGeneration(Object*) override { return 0; }
    int CollectionCount(int, int) override { return 0; }
    int StartNoGCRegion(uint64_t, bool, uint64_t, bool) override { return 0; }
    int EndNoGCRegion() override { return 0; }
    size_t GetTotalBytesInUse() override { return frontier - heapStart; }
    uint64_t GetTotalAllocatedBytes() override { return frontier - heapStart; }
    HRESULT GarbageCollect(int, bool, int) override { return S_OK; }
    unsigned GetMaxGeneration() override { return 0; }
    void SetFinalizationRun(Object*) override {}
    bool RegisterForFinalization(int, Object*) override { return true; }
    int GetLastGCPercentTimeInGC() override { return 0; }
    size_t GetLastGCGenerationSize(int) override { return 0; }
    bool IsPromoted(Object*) override { return true; }
    bool IsHeapPointer(void* p, bool) override { return p >= heapStart && p < frontier; }
    unsigned GetCondemnedGeneration() override { return 0; }
    bool IsGCInProgressHelper(bool) override { return false; }
    unsigned GetGcCount() override { return 0; }
    bool IsThreadUsingAllocationContextHeap(gc_alloc_context*, int) override { return true; }
    bool IsEphemeral(Object*) override { return false; }
    uint32_t WaitUntilGCComplete(bool) override { return 0; }
    void FixAllocContext(gc_alloc_context*, void*, void*) override {}
    size_t GetCurrentObjSize() override { return frontier - heapStart; }
    void SetGCInProgress(bool) override {}
    bool RuntimeStructuresValid() override { return true; }
    void SetSuspensionPending(bool) override {}
    void SetYieldProcessorScalingFactor(float) override {}
    void Shutdown() override {}
    size_t GetLastGCStartTime(int) override { return 0; }
    size_t GetLastGCDuration(int) override { return 0; }
    size_t GetNow() override { return 0; }
    void PublishObject(uint8_t*) override {}
    void SetWaitForGCEvent() override {}
    void ResetWaitForGCEvent() override {}
    bool IsLargeObject(Object*) override { return false; }
    void ValidateObjectMember(Object*) override {}
    segment_handle RegisterFrozenSegment(segment_info*) override { return (segment_handle)1; }
    void UnregisterFrozenSegment(segment_handle) override {}
    bool IsInFrozenSegment(Object* o) override { return !IsHeapPointer(o, false); }
    void ControlEvents(GCEventKeyword, GCEventLevel) override {}
    void ControlPrivateEvents(GCEventKeyword, GCEventLevel) override {}
    int64_t GetTotalPauseDuration() override { return 0; }
    void EnumerateConfigurationValues(void*, ConfigurationValueFunc) override {}
    void UpdateFrozenSegment(segment_handle, uint8_t*, uint8_t*) override {}
    int RefreshMemoryLimit() override { return 0; }
    enable_no_gc_region_callback_status EnableNoGCRegionCallback(NoGCRegionCallbackFinalizerWorkItem*, uint64_t) override { return not_started; }
    FinalizerWorkItem* GetExtraWorkForFinalization() override { return nullptr; }
    uint64_t GetGenerationBudget(int) override { return (uint64_t)-1; }
    size_t GetLOHThreshold() override { return ~(size_t)0; }
};

static Epsilon heap;

#ifdef TSSHARP_REFCOUNT
void rcVisitObjects(void (*visit)(const void*, size_t)) {
    Epsilon::forEachObject([=](Object* o) { visit(o, sizeOf(o)); });
}
#endif

extern "C" __attribute__((visibility("default"))) void GC_VersionInfo(VersionInfo* info) {
    info->MajorVersion = GC_INTERFACE_MAJOR_VERSION;
    info->MinorVersion = GC_INTERFACE_MINOR_VERSION;
    info->BuildVersion = 0;
    info->Name = "epsilon";
}

extern "C" __attribute__((visibility("default"))) HRESULT GC_Initialize(IGCToCLR* runtime, IGCHeap** result, IGCHandleManager** manager, GcDacVars*) {
    if (heap.Initialize() != S_OK) return -1;
    // The true bounds of the heap (see bulk.cpp why), and no object is young, so that single stores set no card. If .NET's
    // barriers are in the program, copying arrays does: into tables that nobody reads.
    WriteBarrierParameters barrier = {};
    size_t first = (size_t)heapStart;
    auto cards = (uint8_t*)mmap(nullptr, HeapSize >> 10, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_NORESERVE, -1, 0);
    if (cards == MAP_FAILED) return -1;
    barrier.operation = WriteBarrierOp::Initialize;
    barrier.is_runtime_suspended = true;
    barrier.card_table = (uint32_t*)(cards - (first >> 11));
    barrier.card_bundle_table = (uint32_t*)(cards + (HeapSize >> 11) + 4096 - (first >> 21));
    barrier.lowest_address = heapStart;
    barrier.highest_address = heapStart + HeapSize;
    barrier.ephemeral_low = barrier.ephemeral_high = (uint8_t*)~(uintptr_t)0;
    runtime->StompWriteBarrier(&barrier);
#ifdef TSSHARP_REFCOUNT
    rcInitialize(heapStart, HeapSize);
    atexit(Epsilon::compareCounts);
#endif
    atexit(Epsilon::census);
    *result = &heap;
    *manager = &handles;
    return S_OK;
}
