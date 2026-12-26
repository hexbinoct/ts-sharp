// What the runtime calls. Most of it is about generations, segments or profilers, which do not exist here.
#include "collect.h"
#include <new>

IGCToCLR* runtime;

[[noreturn]] void fail(const char* message) {
    fprintf(stderr, "Garbage collector: %s\n", message);
    abort();
}

static constexpr unsigned Oldest = 2; // Programs expect three generations. Every collection is a full one.

static size_t physicalMemory() {
    static size_t s_size;
    if (s_size) return s_size;
    size_t size = (size_t)sysconf(_SC_PHYS_PAGES) * (size_t)sysconf(_SC_PAGESIZE);
    // A container may allow less. Its limit is at the top of what it can see (version 2 and version 1 of cgroups).
    static const char* const s_limits[] = {"/sys/fs/cgroup/memory.max", "/sys/fs/cgroup/memory/memory.limit_in_bytes"};
    for (const char* path : s_limits) {
        if (FILE* file = fopen(path, "re")) {
            unsigned long long limit;
            if (fscanf(file, "%llu", &limit) == 1 && limit < size) size = (size_t)limit;
            fclose(file);
        }
    }
    return s_size = size;
}

static size_t residentMemory() {
    unsigned long total = 0, resident = 0;
    if (FILE* file = fopen("/proc/self/statm", "re")) {
        if (fscanf(file, "%lu %lu", &total, &resident) != 2) resident = 0;
        fclose(file);
    }
    return resident * (size_t)sysconf(_SC_PAGESIZE);
}

struct TsGc final : IGCHeap {
    std::atomic<uint32_t> isStopped{0}; // threads wait on it for the end of a collection
    int latencyMode = 1, largeCompactionMode = 1;

    HRESULT Initialize() override {
        settings.hints = setting("TSGC_HINTS", 1) != 0;
        settings.hugeTables = setting("TSGC_HUGE_TABLES", 1) != 0;
        settings.minGarbage = (size_t)(setting("TSGC_MIN_GARBAGE_MB", 32) * (1 << 20));
        settings.epsilon = setting("TSGC_EPSILON", TSGC_EPSILON_DEFAULT) != 0;
        settings.growth = setting("TSGC_GROWTH", 0.25);
        settings.root = setting("TSGC_ROOT", 0);
        settings.limit = (size_t)(setting("TSGC_LIMIT_MB", 0) * (1 << 20));
        settings.memory = (size_t)setting("TSGC_MEMORY_MB", (double)(physicalMemory() / 4 * 3 >> 20)) << 20;
        settings.minBudget = (size_t)(setting("TSGC_MIN_BUDGET_MB", 128) * (1 << 20));
        settings.firstBudget = (size_t)(setting("TSGC_FIRST_BUDGET_MB", 288) * (1 << 20));
        settings.releaseFrom = (size_t)(setting("TSGC_RELEASE_FROM_MB", 4) * (1 << 20));
        settings.minGap = (size_t)setting("TSGC_MIN_GAP", 64);
        settings.largestTiny = (size_t)setting("TSGC_TINY", 256);
        settings.minFree = (size_t)setting("TSGC_MIN_FREE", 1024);
#ifdef TSSHARP_NO_BARRIERS
        constexpr int isSticky = 1; // Barriers cost nothing until they are switched on.
#else
        constexpr int isSticky = 0; // .NET's barrier would record from the first store on, and slowly. For experiments.
#endif
        settings.mostGaps = setting("TSGC_MOST_GAPS", 0.25);
        settings.spare = (size_t)(setting("TSGC_SPARE_MB", 40) * (1 << 20));
        settings.sticky = setting("TSGC_STICKY", isSticky) != 0;
        settings.stickyFrom = (size_t)(setting("TSGC_STICKY_FROM_MB", 512) * (1 << 20));
        settings.fullGrowth = setting("TSGC_FULL_GROWTH", 1.5);
        settings.partialGrowth = setting("TSGC_PARTIAL_GROWTH", 0.125);
        settings.minPartialBudget = (size_t)(setting("TSGC_PARTIAL_BUDGET_MB", 64) * (1 << 20));
        settings.keepsMemory = collector.isCompilation = setting("TSGC_KEEP", 0) > 1; // for tests that do not call StartNoGCRegion
        settings.threads = (int)setting("TSGC_THREADS", (double)runtime->GetCurrentProcessCpuCount());
        settings.verify = (int)setting("TSGC_VERIFY", 0);
        settings.checkCards = settings.verify || setting("TSGC_CHECK_CARDS", 0) != 0;
        settings.stats = (int)setting("TSGC_STATS", 0);
        settings.repeat = (int)setting("TSGC_REPEAT", 0);
        if (settings.threads < 1) settings.threads = 1;
        if (settings.minGap < min_obj_size) settings.minGap = min_obj_size;
        if (!heap.initialize()) return E_OUTOFMEMORY;
        if (setting("TSGC_AGING", 0) != 0) collector.becomeServer(); // for tests: any program that is no compilation
        if (settings.epsilon) heap.budget = ~(size_t)0;
        else heap.computeBudget();
        collector.startOfProcess = nanoseconds();
        if (settings.stats) atexit([] { collector.printTotals(); });

        // There are no generations, so nothing has to know which fields were written. A write is recorded if the object it refers to
        // is "young", from ephemeral_low up: no object is. Copying arrays records without that question, so the tables must be there.
        WriteBarrierParameters barrier = {};
        size_t first = (size_t)heap.start;
        if (heap.isLimited) settings.sticky = false; // The barrier expects the usual size.
#ifdef TSSHARP_NO_BARRIERS
        uint8_t* cards = reserve(settings.sticky ? SmallSpaceSize * 2 >> CardShift : PageSize, PageSize);
#else
        uint8_t* cards = reserve(SmallSpaceSize * 2 >> CardShift, PageSize);
#endif
        uint8_t* bundles = reserve((SmallSpaceSize * 2 >> BundleShift) + PageSize, PageSize);
        if (!cards || !bundles) return E_OUTOFMEMORY;
        barrier.operation = WriteBarrierOp::Initialize;
        barrier.is_runtime_suspended = true;
        heap.cards = cards - (first >> CardShift);
        heap.bundles = bundles - (first >> BundleShift);
        barrier.card_table = (uint32_t*)heap.cards;
        barrier.card_bundle_table = (uint32_t*)heap.bundles;
        barrier.lowest_address = heap.start;
        barrier.highest_address = heap.start + heap.heapSize;
        barrier.ephemeral_low = barrier.ephemeral_high = (uint8_t*)~(uintptr_t)0;
        runtime->StompWriteBarrier(&barrier);
        return S_OK;
    }

    // ---- Allocation

    Object* Alloc(gc_alloc_context* context, size_t size, uint32_t flags) override {
        size = (size + 7) & ~(size_t)7;
        if (size < min_obj_size) size = min_obj_size;
        size -= 8 - HeaderSize;
        Object* object = heap.allocate(context, size, flags, true);
        if (UNLIKELY(!object)) {
            if (heap.isDue()) collector.collect(Collector::Budget);
            object = heap.allocate(context, size, flags, false);
            if (!object && !settings.epsilon) { // The address space is used up. Only after ulimit -v, or for an array of 256 GB.
                collector.collect(Collector::Everything);
                object = heap.allocate(context, size, flags, false);
            }
            if (!object) return nullptr;
        }
        if (flags & GC_ALLOC_FINALIZE) collector.addFinalizable(object);
        return object;
    }

    void PublishObject(uint8_t*) override {}
    void FixAllocContext(gc_alloc_context* context, void*, void*) override {
        heap.endThread(context);
    }
    bool IsThreadUsingAllocationContextHeap(gc_alloc_context*, int) override { return true; }
    size_t GetLOHThreshold() override { return LARGE_OBJECT_SIZE; }

    // ---- Collections

    HRESULT GarbageCollect(int generation, bool, int mode) override {
        if (settings.epsilon) return S_OK;
        // "Optimized" says: a good moment, if it is worth it.
        if (mode & collection_optimized) {
            collector.endHints++;
            if (settings.stats > 1) fprintf(stderr, "GC: a project has ended at %.0f ms, after %.1f MB\n", (double)(nanoseconds() - collector.startOfProcess) / 1e6, (double)heap.sinceCollection.load() / (1 << 20));
        }
        if ((mode & collection_optimized) && (!settings.hints || !collector.isWorthIt())) return S_OK;
        bool givesBack = !collector.isCompilation && (mode & collection_aggressive);
        collector.collect(givesBack ? Collector::GiveBack : generation == 0 || generation == 1 ? Collector::NewObjects : Collector::Everything, givesBack || (mode & collection_non_blocking));
        if (mode & collection_optimized) collector.liveAtEnd = collector.last.liveBytes;
        return S_OK;
    }
    unsigned GetMaxGeneration() override { return Oldest; }
    unsigned GetCondemnedGeneration() override { return Oldest; }
    unsigned WhichGeneration(Object* object) override { return heap.contains(object) ? Oldest : INT32_MAX; }
    int CollectionCount(int generation, int isBackground) override { return isBackground || generation > (int)Oldest ? 0 : (int)collector.count.load(); }
    unsigned GetGcCount() override { return collector.count.load(); }
    bool IsGCInProgressHelper(bool) override { return collector.isRunning.load(std::memory_order_acquire); }
    void SetGCInProgress(bool) override {}
    void SetSuspensionPending(bool) override {}
    void ResetWaitForGCEvent() override { isStopped.store(1, std::memory_order_release); }
    void SetWaitForGCEvent() override {
        isStopped.store(0, std::memory_order_release);
        futexWake(isStopped, INT32_MAX);
    }
    uint32_t WaitUntilGCComplete(bool) override {
        isWanted.store(true, std::memory_order_relaxed);
        while (isStopped.load(std::memory_order_acquire)) futexWait(isStopped, 1);
        return 0;
    }
    bool RuntimeStructuresValid() override { return true; }
    void SetYieldProcessorScalingFactor(float) override {}
    void Shutdown() override {}

    // ---- Objects

    bool IsPromoted(Object* object) override { return heap.isMarked(object); }
    bool IsHeapPointer(void* p, bool) override { return heap.contains(p); }
    bool IsEphemeral(Object*) override { return false; }
    bool IsLargeObject(Object* object) override { return heap.contains(object) && heap.isLarge(object); }
    Object* GetContainingObject(void* p, bool) override { return heap.findObject(p); }
    Object* NextObj(Object*) override { return nullptr; }
    void ValidateObjectMember(Object*) override {}

    segment_handle RegisterFrozenSegment(segment_info* info) override {
        auto memory = (uint8_t*)info->pvMem;
        collector.addProgramObjects(memory + info->ibFirstObject, memory + info->ibAllocated);
        return (segment_handle)memory;
    }
    void UnregisterFrozenSegment(segment_handle) override {}
    void UpdateFrozenSegment(segment_handle, uint8_t*, uint8_t*) override {}
    bool IsInFrozenSegment(Object* object) override { return !heap.contains(object); }

    // ---- Finalizers

    size_t GetNumberOfFinalizable() override { return collector.toFinalize(); }
    Object* GetNextFinalizable() override { return collector.nextToFinalize(); }
    bool RegisterForFinalization(int, Object* object) override {
        collector.addFinalizable(object);
        return true;
    }
    void SetFinalizationRun(Object* object) override { collector.removeFinalizable(object); }
    FinalizerWorkItem* GetExtraWorkForFinalization() override { return nullptr; }

    // ---- What System.GC reports

    void GetMemoryInfo(uint64_t* highLoad, uint64_t* available, uint64_t* load, uint64_t* heapSize, uint64_t* fragmented, uint64_t* committed,
        uint64_t* promoted, uint64_t* pinned, uint64_t* finalizable, uint64_t* index, uint32_t* generation, uint32_t* pausePercent,
        bool* isCompaction, bool* isConcurrent, uint64_t* generations, uint64_t* pauses, int kind) override {
        const LastCollection& last = collector.last;
        // There are no partial or background collections to report about.
        bool isKnown = kind == gc_kind_any || kind == gc_kind_full_blocking;
        *highLoad = physicalMemory() / 10 * 9;
        *available = physicalMemory();
        *load = residentMemory();
        *heapSize = isKnown ? last.heapBytes : 0;
        *fragmented = isKnown ? last.freeBytes : 0;
        *committed = isKnown ? last.heapBytes : 0;
        *promoted = isKnown ? last.liveBytes : 0;
        *pinned = 0;
        *finalizable = last.finalizable;
        *index = isKnown ? collector.count.load() - collector.givenUp : 0;
        *generation = Oldest;
        *pausePercent = (uint32_t)(GetLastGCPercentTimeInGC() * 100);
        *isCompaction = *isConcurrent = false;
        memset(generations, 0, 5 * 4 * sizeof(uint64_t));
        generations[Oldest * 4 + 2] = *heapSize;
        generations[Oldest * 4 + 3] = *fragmented;
        pauses[0] = isKnown ? last.pause / 100 : 0;
        pauses[1] = 0;
    }
    uint32_t GetMemoryLoad() override { return (uint32_t)(residentMemory() * 100 / physicalMemory()); }
    size_t GetTotalBytesInUse() override { return collector.last.liveBytes + heap.sinceCollection.load(); }
    uint64_t GetTotalAllocatedBytes() override { return heap.totalAllocated(); }
    size_t GetCurrentObjSize() override { return GetTotalBytesInUse(); }
    size_t GetLastGCGenerationSize(int generation) override { return generation == (int)Oldest ? collector.last.liveBytes : 0; }
    uint64_t GetGenerationBudget(int generation) override { return generation == 0 ? heap.budget : 0; }
    int GetLastGCPercentTimeInGC() override {
        uint64_t passed = nanoseconds() - collector.startOfProcess;
        return passed ? (int)(collector.totalPause * 100 / passed) : 0;
    }
    int64_t GetTotalPauseDuration() override { return (int64_t)(collector.totalPause / 100); }
    size_t GetNow() override { return nanoseconds() / 1000000; }
    size_t GetLastGCStartTime(int) override { return collector.last.started / 1000000; }
    size_t GetLastGCDuration(int) override { return collector.last.pause / 1000000; }

    int GetGcLatencyMode() override { return latencyMode; }
    int SetGcLatencyMode(int mode) override {
        if (mode == 3) collector.becomeServer(); // GCLatencyMode.SustainedLowLatency. Only HeapTrimmer sets it.
        latencyMode = mode;
        return 0;
    }
    int GetLOHCompactionMode() override { return largeCompactionMode; }
    void SetLOHCompactionMode(int mode) override { largeCompactionMode = mode; }
    /// In ts-sharp this comes at the start of a compilation, from a process that will end with it (BatchHeap). Elsewhere it is a promise
    /// not to collect, which we do not give.
    int StartNoGCRegion(uint64_t, bool, uint64_t, bool) override {
        collector.isCompilation = true;
        settings.keepsMemory = setting("TSGC_KEEP", 1) != 0;
        return start_no_gc_no_memory;
    }
    int EndNoGCRegion() override { return end_no_gc_not_in_progress; }
    enable_no_gc_region_callback_status EnableNoGCRegionCallback(NoGCRegionCallbackFinalizerWorkItem*, uint64_t) override { return not_started; }
    int RefreshMemoryLimit() override { return refresh_success; }
    void EnumerateConfigurationValues(void* context, ConfigurationValueFunc report) override {
        collector.wasAsked = true;
        report(context, "TsGcGrowthPercent", "TsGcGrowthPercent", GCConfigurationType::Int64, (int64_t)(settings.growth * 100));
        report(context, "TsGcMinBudget", "TsGcMinBudget", GCConfigurationType::Int64, (int64_t)settings.minBudget);
        report(context, "TsGcThreads", "TsGcThreads", GCConfigurationType::Int64, settings.threads);
        report(context, "TsGcAging", "TsGcAging", GCConfigurationType::Int64, collector.ages());
    }

    // ---- Not there: segments, background collections, notifications, profilers

    bool IsValidSegmentSize(size_t) override { return true; }
    bool IsValidGen0MaxSize(size_t) override { return true; }
    size_t GetValidSegmentSize(bool) override { return BlockSize; }
    void SetReservedVMLimit(size_t) override {}
    void WaitUntilConcurrentGCComplete() override {}
    bool IsConcurrentGCInProgress() override { return false; }
    void TemporaryEnableConcurrentGC() override {}
    void TemporaryDisableConcurrentGC() override {}
    bool IsConcurrentGCEnabled() override { return false; }
    HRESULT WaitUntilConcurrentGCCompleteAsync(int) override { return S_OK; }
    bool RegisterForFullGCNotification(uint32_t, uint32_t) override { return false; }
    bool CancelFullGCNotification() override { return false; }
    int WaitForFullGCApproach(int) override { return wait_full_gc_na; }
    int WaitForFullGCComplete(int) override { return wait_full_gc_na; }
    void DiagWalkObject(Object* object, walk_fn walk, void* context) override {
        if (!object->type->containsPointers()) return;
        bool goesOn = true;
        forEachReference(object, object->size(), [&](Object** field) { if (goesOn && *field) goesOn = walk(*field, context); });
    }
    void DiagWalkObject2(Object*, walk_fn2, void*) override {}
    void DiagWalkHeap(walk_fn, void*, int, bool) override {}
    void DiagWalkHeapWithACHandling(walk_fn, void*, int, bool) override {}
    void DiagWalkSurvivorsWithType(void*, record_surv_fn, void*, walk_surv_type, int) override {}
    void DiagWalkFinalizeQueue(void*, fq_walk_fn) override {}
    void DiagScanFinalizeQueue(fq_scan_fn, ScanContext*) override {}
    void DiagScanHandles(handle_scan_fn, int, ScanContext*) override {}
    void DiagScanDependentHandles(handle_scan_fn, int, ScanContext*) override {}
    void DiagDescrGenerations(gen_walk_fn, void*) override {}
    void DiagTraceGCSegments() override {}
    void DiagGetGCSettings(EtwGCSettingsInfo* info) override { *info = {}; }
    bool StressHeap(gc_alloc_context*) override { return false; }
    void ControlEvents(GCEventKeyword, GCEventLevel) override {}
    void ControlPrivateEvents(GCEventKeyword, GCEventLevel) override {}
    unsigned int GetGenerationWithRange(Object* object, uint8_t** start, uint8_t** allocated, uint8_t** reserved) override {
        *start = heap.start;
        *allocated = *reserved = heap.start + heap.heapSize;
        return WhichGeneration(object);
    }
    void NullBridgeObjectsWeakRefs(size_t, void*) override {}
};

#define EXPORT extern "C" __attribute__((visibility("default")))

EXPORT void GC_VersionInfo(VersionInfo* info) {
    info->MajorVersion = GC_INTERFACE_MAJOR_VERSION;
    info->MinorVersion = GC_INTERFACE_MINOR_VERSION;
    info->BuildVersion = 0;
    info->Name = "ts-sharp GC";
}

EXPORT HRESULT GC_Initialize(IGCToCLR* clr, IGCHeap** gcHeap, IGCHandleManager** gcHandles, GcDacVars*) {
    alignas(TsGc) static uint8_t s_memory[sizeof(TsGc)];
    runtime = clr;
    *gcHeap = new (s_memory) TsGc();
    *gcHandles = &handleTable; // The runtime initializes both.
    return S_OK;
}
