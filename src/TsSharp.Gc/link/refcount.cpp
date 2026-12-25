// For measurements of reference counting: the part of refbarriers.S in C++. Linked with epsilon.cpp, which never frees anything.
//
// With RC=6: TSSHARP_RC_STATS=FILE writes what was stored, and compares the counts with the references that are in the heap at the end.
// With RC=8: TSSHARP_RC_SITES=FILE writes the types and the allocating functions of the objects that were never stored into the heap,
// TSSHARP_RC_FUNCTIONS has the functions of the program (tools/gcrefcount/sites.py makes it), and with TSSHARP_RC_LIMIT_MB the program
// ends after so many MB, for programs that allocate more than there is memory.
// Without AVX, see SAVE in refbarriers.S.
#pragma clang attribute push(__attribute__((target("no-avx"))), apply_to = function)
#include <stddef.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <atomic>
#include "refcount.h"

extern "C" {
__attribute__((visibility("hidden"))) uint8_t* rcHeapStart = (uint8_t*)~(uintptr_t)0; // Nothing is in the heap before there is one.
__attribute__((visibility("hidden"))) size_t rcHeapSize;
__attribute__((visibility("hidden"))) uint64_t* rcBits;
__attribute__((visibility("hidden"), tls_model("local-exec"))) thread_local uint64_t* rcBuffer;
__attribute__((visibility("hidden"), tls_model("local-exec"))) thread_local uint32_t rcNext;
}

static bool inHeap(const void* p) { return (size_t)((const uint8_t*)p - rcHeapStart) < rcHeapSize; }

/// Whether this is where an object begins: its first word is a type, and those are part of the program. A copied struct can also have
/// words that are no references, with whatever the stack held before in
/// their padding, and the runtime does not say which.
static bool isObject(const void* p) {
    if (!inHeap(p) || ((uintptr_t)p & 7)) return false;
    uintptr_t type = *(const uintptr_t*)p;
    return !(type & 7) && type - (uintptr_t)&rcHeapStart + ((uintptr_t)1 << 28) < (uintptr_t)1 << 29;
}

#if RC == 6
static constexpr size_t RegionShift = 16;
static size_t regionOf(const void* p) { return (size_t)((const uint8_t*)p - rcHeapStart - 8) >> RegionShift; } // The first chunk starts at 8.
static uint8_t* s_owner;            // thread of each 64 KB
static uint32_t* s_time;            // MB allocated when it was handed out
static thread_local uint8_t s_thread;
static std::atomic<uint32_t> s_threads;
static std::atomic<uint64_t> s_allocated;
struct alignas(64) Counters {
    // One store: into the heap or not; what was there and what is there now: null, part of the program, in the heap
    uint64_t outside, pairs[3][3], same;
    uint64_t toOwn, toOthers;       // stores: into memory that this thread has allocated, or another one
    uint64_t ownCounts, otherCounts; // changes of a count: of an object of this thread, or not
    uint64_t old[4];                // stores into objects older than 1, 16, 64 and 128 MB of allocation
    uint64_t bulkCalls, bulkOutside, bulkReferences, bulkPairs[3][3];
    uint64_t exchanges;
};
static Counters s_counters[256];

static int kind(const void* p) { return !p ? 0 : inHeap(p) ? 2 : 1; }

static std::atomic<uint32_t> s_strange;
static void count(const void* object, int by) {
    if (!inHeap(object)) return;
    if (!isObject(object)) {
        s_strange.fetch_add(1);
        return;
    }
    __atomic_fetch_add((int32_t*)((uint8_t*)object - 8), by, __ATOMIC_RELAXED);
    if (by > 0) {
        size_t offset = (uint8_t*)object - rcHeapStart;
        uint64_t bit = (uint64_t)1 << ((offset >> 3) & 63);
        if (!(rcBits[offset >> 9] & bit)) __atomic_fetch_or(&rcBits[offset >> 9], bit, __ATOMIC_RELAXED);
    }
    Counters& c = s_counters[s_thread];
    (s_owner[regionOf(object)] == s_thread ? c.ownCounts : c.otherCounts)++;
}

static void note(Counters& c, void* slot) {
    size_t region = regionOf(slot);
    (s_owner[region] == s_thread ? c.toOwn : c.toOthers)++;
    uint32_t age = (uint32_t)(s_allocated.load(std::memory_order_relaxed) >> 20) - s_time[region];
    c.old[0] += age >= 1, c.old[1] += age >= 16, c.old[2] += age >= 64, c.old[3] += age >= 128;
}

extern "C" __attribute__((visibility("hidden"))) void rcStore(void** slot, void* object, int isChecked) {
    void* before = __atomic_exchange_n(slot, object, __ATOMIC_SEQ_CST);
    Counters& c = s_counters[s_thread];
    if (isChecked && !inHeap(slot)) {
        c.outside++;
        return;
    }
    c.pairs[kind(before)][kind(object)]++;
    c.same += before == object;
    note(c, slot);
    count(object, 1);
    count(before, -1);
}

extern "C" __attribute__((visibility("hidden"))) void rcExchange(void** slot, void* object, void* before) {
    if (!inHeap(slot)) return;
    s_counters[s_thread].exchanges++;
    count(object, 1);
    count(before, -1);
}

void rcChunk(uint8_t* start, size_t size) {
    static thread_local bool s_hasNumber;
    if (!s_hasNumber) s_hasNumber = true, s_thread = (uint8_t)s_threads.fetch_add(1);
    uint32_t now = (uint32_t)(s_allocated.fetch_add(size) >> 20);
    for (size_t r = regionOf(start); r <= regionOf(start + size - 1); r++) s_owner[r] = s_thread, s_time[r] = now;
}

bool rcWasStored(const void* object) {
    size_t offset = (uint8_t*)object - rcHeapStart;
    return rcBits[offset >> 9] >> ((offset >> 3) & 63) & 1;
}

void rcReport(const RcTotals& t) {
    const char* path = getenv("TSSHARP_RC_STATS");
    if (!path) return;
    FILE* file = fopen(path, "w");
    if (!file) return;
    Counters sum = {};
    for (auto& c : s_counters)
        for (size_t i = 0; i < sizeof(Counters) / 8; i++) ((uint64_t*)&sum)[i] += ((uint64_t*)&c)[i];
    auto print = [&](const char* name, uint64_t value) { fprintf(file, "%-58s %12.3f M\n", name, (double)value / 1e6); };
    const char* kinds[] = {"null", "program", "heap"};
    uint64_t stores = 0, bulk = 0;
    for (auto& row : sum.pairs) for (uint64_t n : row) stores += n;
    print("single stores into the heap", stores);
    for (int a = 0; a < 3; a++)
        for (int b = 0; b < 3; b++) {
            char name[80];
            snprintf(name, sizeof name, "  %s -> %s", kinds[a], kinds[b]);
            print(name, sum.pairs[a][b]);
        }
    print("  same reference again", sum.same);
    print("  into memory of the same thread", sum.toOwn);
    print("  into memory of another thread", sum.toOthers);
    print("  into objects older than 1 MB of allocation", sum.old[0]);
    print("  into objects older than 16 MB", sum.old[1]);
    print("  into objects older than 64 MB", sum.old[2]);
    print("  into objects older than 128 MB", sum.old[3]);
    print("checked stores that were not into the heap", sum.outside);
    print("exchanges in the heap", sum.exchanges);
    print("copies of several references into the heap", sum.bulkCalls);
    print("  not into the heap", sum.bulkOutside);
    for (auto& row : sum.bulkPairs) for (uint64_t n : row) bulk += n;
    print("references copied by them", bulk);
    for (int a = 0; a < 3; a++)
        for (int b = 0; b < 3; b++) {
            char name[80];
            snprintf(name, sizeof name, "  %s -> %s", kinds[a], kinds[b]);
            print(name, sum.bulkPairs[a][b]);
        }
    print("words in copied structs that only look like references", s_strange.load());
    print("changes of a count, object of the same thread", sum.ownCounts);
    print("changes of a count, object of another thread", sum.otherCounts);
    print("objects", t.objects);
    print("  with count 0", t.zero);
    print("  never stored into the heap", t.neverStored);
    fprintf(file, "%-58s %12.3f MB\n%-58s %12.3f MB\n%-58s %12.3f MB\n", "objects", (double)t.bytes / (1 << 20), "  with count 0", (double)t.zeroBytes / (1 << 20),
        "  never stored into the heap", (double)t.neverStoredBytes / (1 << 20));
    print("references between objects at the end", t.references);
    print("objects whose count is too high", t.tooHigh);
    print("  by so many references (overwritten without a barrier)", t.tooHighBy);
    print("objects whose count is too low", t.tooLow);
    print("  by so many references (stored without a barrier)", t.tooLowBy);
    print("threads", s_threads.load());
    fclose(file);
}
#elif RC == 8
#include <link.h>
#include <pthread.h>
#include <unistd.h>

/// Each object keeps the number of its site in the unused bytes in front of it.
struct Site {
    std::atomic<uint64_t> key; // of the other three
    void* type;
    uint32_t function, direct; // the innermost function of ts-sharp on the stack, and the one that called the allocator
    uint64_t objects, bytes, neverStored, neverStoredBytes;
};
static constexpr uint32_t MaxSites = 1 << 20;
static Site* s_sites;
struct Function { uint32_t start, isOurs; };
static Function* s_functions;
static uint32_t s_functionCount;
static uintptr_t s_base;
static std::atomic<uint64_t> s_allocated;
static uint64_t s_limit;
static thread_local uintptr_t s_stackEnd;

static const Function* findFunction(uintptr_t address) {
    uint32_t offset = (uint32_t)(address - s_base), low = 0, high = s_functionCount;
    if (address - s_base >= 1u << 30) return nullptr;
    while (low < high) {
        uint32_t middle = (low + high) / 2;
        if (s_functions[middle].start <= offset) low = middle + 1;
        else high = middle;
    }
    return low ? &s_functions[low - 1] : nullptr;
}

/// frame: rbp of our caller and the address it returns to.
extern "C" __attribute__((visibility("hidden"))) void* rcAllocated(uint8_t* object, uintptr_t* frame) {
    if (!s_functionCount || !object) return object;
    if (!s_stackEnd) {
        pthread_attr_t attributes;
        void* low;
        size_t size;
        pthread_getattr_np(pthread_self(), &attributes);
        pthread_attr_getstack(&attributes, &low, &size);
        pthread_attr_destroy(&attributes);
        s_stackEnd = (uintptr_t)low + size;
    }
    const Function* direct = findFunction(frame[1]);
    const Function* function = direct;
    for (int depth = 0; depth < 12 && function && !function->isOurs; depth++) {
        auto next = (uintptr_t*)frame[0];
        if (next <= frame || (uintptr_t)(next + 2) > s_stackEnd || ((uintptr_t)next & 7)) break;
        frame = next;
        function = findFunction(frame[1]);
    }
    void* type = *(void**)object;
    uint32_t f = function ? function->start : 0, d = direct ? direct->start : 0;
    uint64_t key = ((uint64_t)(uintptr_t)type * 0x9E3779B97F4A7C15u) ^ ((uint64_t)f * 0xC2B2AE3D27D4EB4Fu) ^ ((uint64_t)d * 0x165667B19E3779F9u) | 1;
    uint32_t i = (uint32_t)(key >> 44);
    while (true) {
        uint64_t there = s_sites[i].key.load(std::memory_order_relaxed);
        if (!there && s_sites[i].key.compare_exchange_strong(there, key)) {
            s_sites[i].type = type, s_sites[i].function = f, s_sites[i].direct = d;
            break;
        }
        if (there == key) break;
        i = (i + 1) & (MaxSites - 1);
    }
    ((uint32_t*)object)[-2] = i;
    return object;
}

bool rcWasStored(const void* object) {
    size_t offset = (uint8_t*)object - rcHeapStart;
    return rcBits[offset >> 9] >> ((offset >> 3) & 63) & 1;
}

void rcCountSite(const void* object, size_t bytes) {
    Site& site = s_sites[((const uint32_t*)object)[-2]];
    site.objects++, site.bytes += bytes;
    if (!rcWasStored(object)) site.neverStored++, site.neverStoredBytes += bytes;
}

static void writeSites() {
    FILE* file = fopen(getenv("TSSHARP_RC_SITES"), "w");
    if (!file) return;
    for (uint32_t i = 0; i < MaxSites; i++) {
        Site& s = s_sites[i];
        if (s.objects) fprintf(file, "%lx %x %x %lu %lu %lu %lu\n", s.type ? (uintptr_t)s.type - s_base : 0, s.function, s.direct, s.objects, s.bytes, s.neverStored, s.neverStoredBytes);
    }
    fclose(file);
}
void rcReport(const RcTotals&) { writeSites(); }

void rcChunk(uint8_t*, size_t size) {
    if (s_allocated.fetch_add(size) + size < s_limit || !s_limit) return;
    static std::atomic<bool> s_isEnding;
    if (s_isEnding.exchange(true)) while (true) pause();
    rcVisitObjects(rcCountSite); // The others go on meanwhile. What they allocate in their last chunks may be missing.
    writeSites();
    _exit(0);
}

static void initializeSites() {
    if (!getenv("TSSHARP_RC_SITES")) return;
    dl_iterate_phdr([](dl_phdr_info* info, size_t, void*) { s_base = info->dlpi_addr; return 1; }, nullptr);
    s_sites = (Site*)mmap(nullptr, sizeof(Site) * MaxSites, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_NORESERVE, -1, 0);
    s_functions = (Function*)malloc(sizeof(Function) << 17);
    if (const char* limit = getenv("TSSHARP_RC_LIMIT_MB")) s_limit = strtoull(limit, nullptr, 10) << 20;
    uint32_t count = 0;
    FILE* file = fopen(getenv("TSSHARP_RC_FUNCTIONS"), "r");
    while (file && count < 1 << 17 && fscanf(file, "%x %u", &s_functions[count].start, &s_functions[count].isOurs) == 2) count++;
    s_functionCount = count;
}
#else
void rcChunk(uint8_t*, size_t) {
#if RC == 5 || RC == 2 || RC == 3 || RC == 7
    if (!rcBuffer) rcBuffer = (uint64_t*)mmap(nullptr, 1 << 20, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
#endif
}
void rcReport(const RcTotals&) {}
bool rcWasStored(const void*) { return false; }
#endif

void rcInitialize(uint8_t* start, size_t size) {
    auto table = [](size_t bytes) { return mmap(nullptr, bytes, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_NORESERVE, -1, 0); };
#if RC == 6
    s_owner = (uint8_t*)table(size >> RegionShift);
    s_time = (uint32_t*)table((size >> RegionShift) * 4);
#endif
#if RC == 8
    initializeSites();
#endif
    rcBits = (uint64_t*)table(size / 64);
    rcHeapSize = size;
    rcHeapStart = start;
}

/// Linked with --wrap.
extern "C" void __wrap_RhBulkMoveWithWriteBarrier(size_t* to, const size_t* from, size_t bytes) {
    size_t count_ = bytes / sizeof(size_t);
#if RC == 6
    Counters& c = s_counters[s_thread];
    if (inHeap(to)) {
        c.bulkCalls++;
        for (size_t i = 0; i < count_; i++) {
            c.bulkPairs[kind((void*)to[i])][kind((void*)from[i])]++;
            count((void*)from[i], 1);
        }
        for (size_t i = 0; i < count_; i++) count((void*)to[i], -1);
    } else {
        c.bulkOutside++;
    }
#elif RC == 2 || RC == 3 || RC == 7
    auto add = [](size_t object, int by) {
        if (!isObject((void*)object)) return;
        auto place = (int32_t*)(object - 8);
#if RC == 2
        *place += by;
#else
        __atomic_fetch_add(place, by, __ATOMIC_RELAXED);
#endif
    };
    if (inHeap(to)) {
        for (size_t i = 0; i < count_; i++) add(from[i], 1);
        for (size_t i = 0; i < count_; i++) add(to[i], -1);
    }
#elif RC == 4
    if (inHeap(to)) {
        // Whole words of the bitmap.
        size_t first = ((uint8_t*)to - rcHeapStart) >> 9, last = ((uint8_t*)(to + count_) - 1 - rcHeapStart) >> 9;
        for (size_t w = first; count_ && w <= last; w++)
            if (rcBits[w]) __builtin_trap();
    }
#elif RC == 8
    if (inHeap(to)) {
        for (size_t i = 0; i < count_; i++) {
            if (!isObject((void*)from[i])) continue;
            size_t offset = (uint8_t*)from[i] - rcHeapStart;
            __atomic_fetch_or(&rcBits[offset >> 9], (uint64_t)1 << ((offset >> 3) & 63), __ATOMIC_RELAXED);
        }
    }
#elif RC == 5
    if (inHeap(to) && rcBuffer) {
        for (size_t i = 0; i < count_; i++, rcNext++) {
            uint64_t* entry = rcBuffer + (rcNext & 0xFFFF) * 2;
            entry[0] = to[i], entry[1] = from[i];
        }
    }
#endif
    if (to <= from || from + count_ <= to) {
        for (size_t i = 0; i < count_; i++) ((volatile size_t*)to)[i] = from[i];
    } else {
        for (size_t i = count_; i-- > 0;) ((volatile size_t*)to)[i] = from[i];
    }
}
#pragma clang attribute pop
