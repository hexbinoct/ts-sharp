// A garbage collector for .NET NativeAOT that never frees anything, and writes down what the heap looked like:
// every object with its type, size, thread, phase of the compiler, and the time (in bytes allocated) of its birth and death.
//
// Memory is handed out in order of allocation, per thread, and no address is used twice. Every N MB all threads are stopped,
// and a full trace finds out what is still in use. What is not is overwritten, so that a mistake in the trace would be noticed:
// the program crashes, or its output differs. See README.md for how to run it.
#include "gcenv_min.h"
#include "format.h"

#include <atomic>
#include <dlfcn.h>
#include <errno.h>
#include <fcntl.h>
#include <link.h>
#include <pthread.h>
#include <stdio.h>
#include <stdlib.h>
#include <sys/mman.h>
#include <time.h>
#include <unistd.h>
#include <algorithm>
#include <vector>

namespace
{
constexpr uint64_t HeapBase = 0x100000000000, HeapReserve = 1ull << 40;
constexpr uint64_t ChunkSize = 8192, RegionSize = 1 << 20, PageSize = 4096;
constexpr uint32_t FinalizerRun = 0x40000000, IsHash = 1 << 26, IsHashOrIndex = 1 << 27;

[[noreturn]] void Fail(const char* what)
{
    fprintf(stderr, "gcstudy: %s (%s)\n", what, strerror(errno));
    _exit(97);
}

const char* Setting(const char* name)
{
    const char* value = getenv(name);
    return value && *value ? value : nullptr;
}

// Address space; the system adds memory where it is touched.
template <typename T> T* Reserve(uint64_t bytes, uint64_t address = 0)
{
    void* p = mmap((void*)address, bytes, PROT_READ | PROT_WRITE,
                   MAP_PRIVATE | MAP_ANONYMOUS | MAP_NORESERVE | (address ? MAP_FIXED_NOREPLACE : 0), -1, 0);
    if (p == MAP_FAILED) Fail("no address space");
    return (T*)p;
}

uint64_t Now()
{
    timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return t.tv_sec * 1000000000ull + t.tv_nsec;
}

struct Lock
{
    pthread_mutex_t mutex = PTHREAD_MUTEX_INITIALIZER;
    void lock() { pthread_mutex_lock(&mutex); }
    void unlock() { pthread_mutex_unlock(&mutex); }
};
struct Holder
{
    Lock& l;
    explicit Holder(Lock& l) : l(l) { l.lock(); }
    ~Holder() { l.unlock(); }
};

struct Bitmap
{
    uint64_t* words = nullptr;
    void Init(uint64_t bits) { words = Reserve<uint64_t>(bits / 8); }
    bool Get(uint64_t i) const { return words[i >> 6] >> (i & 63) & 1; }
    void Set(uint64_t i) { words[i >> 6] |= 1ull << (i & 63); }
    bool TestAndSet(uint64_t i)
    {
        uint64_t& w = words[i >> 6];
        uint64_t bit = 1ull << (i & 63);
        if (w & bit) return true;
        w |= bit;
        return false;
    }
    void Clear(uint64_t bits) { memset(words, 0, (bits + 63) / 64 * 8); }
};

// ---- State

IGCToCLR* g_ee;
const char* g_out;
uint64_t g_interval = 8 << 20, g_sampling = 1, g_imageAt = ~0ull;
bool g_poison = true, g_free;
double g_sticky = 0;         // simulate collections of new objects; all objects when the heap is so many times the size after the last such collection
uint64_t g_stickyFrom;
uint64_t g_exeBase;
bool g_stopped; // no more records: the process ends

Lock g_allocLock, g_gcLock, g_handleLock, g_finalLock;
uint64_t g_top = HeapBase; // address space used
std::atomic<uint64_t> g_clock{0};
uint64_t g_lastTrace, g_startNanos, g_traceNanos;
Chunk* g_chunks;
uint64_t g_chunkCount, g_walkedChunks;
Obj* g_objs;
uint64_t g_objCount;
uint16_t* g_epochOf;         // per 8 KB of heap
uint16_t g_epoch;            // number of the next trace
Bitmap g_marks, g_stickyMarks, g_starts, g_pagesLive, g_pagesFreed, g_pagesSeen;
uint8_t* g_cards;            // a byte per 512 bytes of heap: stores into chunks that are older than the last trace
Object** g_stack;
uint64_t g_stackTop;
std::vector<TraceInfo> g_traces;
TraceInfo* g_now;
std::vector<TypeInfo> g_types;
std::vector<Object*> g_finalizable, g_toFinalize;
size_t g_nextToFinalize;
std::vector<segment_info> g_frozen;
uint64_t g_liveBytes;
std::vector<Object*> g_roots;

struct ThreadState
{
    uint64_t region = 0, regionEnd = 0;
    uint64_t chunk = ~0ull;
    uint8_t id;
    uintptr_t stackHigh;
};
uint32_t g_threads;

// ---- Phases: which part of the compiler is running, found by the functions on the stack

struct PhaseRange { uint64_t start, end; Phase phase; };
std::vector<PhaseRange> g_phases;

void LoadPhases(const char* path)
{
    FILE* f = fopen(path, "r");
    if (!f) Fail(path);
    unsigned long long start, end;
    int phase;
    while (fscanf(f, "%llx %llx %d", &start, &end, &phase) == 3) g_phases.push_back({start + g_exeBase, end + g_exeBase, (Phase)phase});
    fclose(f);
}

__attribute__((noinline)) uint8_t FindPhase(uintptr_t stackHigh)
{
    if (g_phases.empty()) return PhaseOther;
    uintptr_t frame = (uintptr_t)__builtin_frame_address(0);
    for (int depth = 0; depth < 2000; depth++)
    {
        uintptr_t next = ((uintptr_t*)frame)[0], ip = ((uintptr_t*)frame)[1];
        auto range = std::upper_bound(g_phases.begin(), g_phases.end(), ip, [](uint64_t ip, const PhaseRange& r) { return ip < r.start; });
        if (range != g_phases.begin() && ip < (--range)->end) return range->phase;
        if (next <= frame || next + 16 > stackHigh || next & 7) break;
        frame = next;
    }
    return PhaseOther;
}

// ---- Types

struct TypeTable
{
    struct Entry { MethodTable* mt; uint16_t index; };
    std::vector<Entry> entries = std::vector<Entry>(1 << 16);
    uint16_t Find(MethodTable* mt)
    {
        size_t i = ((uintptr_t)mt * 0x9E3779B97F4A7C15ull) >> 48;
        while (entries[i].mt != mt)
        {
            if (!entries[i].mt)
            {
                if (g_types.size() > 40000) Fail("too many types");
                entries[i] = {mt, (uint16_t)g_types.size()};
                g_types.push_back({(uint64_t)mt - g_exeBase, mt->flags, mt->baseSize});
                break;
            }
            i = (i + 1) & 0xFFFF;
        }
        return entries[i].index;
    }
};
TypeTable* g_typeTable;

// ---- Handles

struct Handle
{
    Object* object; // the runtime reads it through the handle
    Object* second;
    void* extra;
    Handle* nextFree;
    int32_t type;   // -1: free
};
std::vector<Handle*> g_handleBlocks;
Handle* g_freeHandles;
constexpr int HandlesPerBlock = 4096;

Handle* NewHandle(Object* object, int type, Object* second = nullptr, void* extra = nullptr)
{
    Holder h(g_handleLock);
    if (!g_freeHandles)
    {
        Handle* block = (Handle*)calloc(HandlesPerBlock, sizeof(Handle));
        for (int i = HandlesPerBlock - 1; i >= 0; i--)
        {
            block[i].type = -1;
            block[i].nextFree = g_freeHandles;
            g_freeHandles = &block[i];
        }
        g_handleBlocks.push_back(block);
    }
    Handle* handle = g_freeHandles;
    g_freeHandles = handle->nextFree;
    *handle = {object, second, extra, nullptr, type};
    return handle;
}

void FreeHandle(OBJECTHANDLE h)
{
    Holder holder(g_handleLock);
    Handle* handle = (Handle*)h;
    handle->object = nullptr;
    handle->type = -1;
    handle->nextFree = g_freeHandles;
    g_freeHandles = handle;
}

template <typename F> void ForEachHandle(F f)
{
    for (Handle* block : g_handleBlocks)
        for (int i = 0; i < HandlesPerBlock; i++)
            if (block[i].type >= 0) f(block[i]);
}

// ---- Trace

inline bool InHeap(const void* p) { return (uint64_t)p - HeapBase < g_top - HeapBase; }
inline uint64_t BitOf(const void* p) { return ((uint64_t)p - HeapBase) >> 3; }
inline bool IsMarked(Object* o) { return !InHeap(o) || g_marks.Get(BitOf(o)); }
inline uint16_t EpochOf(const void* p) { return g_epochOf[((uint64_t)p - HeapBase) / ChunkSize]; }

inline void Visit(Object* o)
{
    if (g_marks.TestAndSet(BitOf(o))) return;
    size_t size = o->Size();
    g_now->liveObjects++;
    g_now->liveBytes += size;
    if (EpochOf(o) == g_epoch)
    {
        g_now->newLiveObjects++;
        g_now->newLiveBytes += size;
    }
    if (g_free)
    {
        uint64_t start = (uint64_t)o - 8 - HeapBase;
        for (uint64_t page = start / PageSize; page <= (start + size - 1) / PageSize; page++) g_pagesLive.Set(page);
    }
    if (!o->mt->HasPointers()) return;
    g_stack[g_stackTop++] = o;
    if (EpochOf(o) == g_epoch) return;
    uint64_t start = (uint64_t)o - 8 - HeapBase;
    for (uint64_t card = start / 2048; card <= (start + size - 1) / 2048; card++)
        if (*(uint32_t*)(g_cards + card * 4))
        {
            g_now->dirtyObjects++;
            g_now->dirtyBytes += std::min<uint64_t>(size, 2048);
        }
}

void CountCards()
{
    for (uint64_t card = 0; card < (g_top - HeapBase) / 2048; card++)
        if (uint32_t four = ((uint32_t*)g_cards)[card])
        {
            g_now->dirty2K++;
            g_now->dirty512 += __builtin_popcount(four);
        }
}

// Calls f with the address of each reference in the object (gcdesc.h describes the format).
template <typename F> inline void ForEachReference(Object* o, F f)
{
    MethodTable* mt = o->mt;
    intptr_t count = ((intptr_t*)mt)[-1];
    size_t size = o->Size();
    if (count > 0)
    {
        intptr_t* series = (intptr_t*)mt - 1;
        for (intptr_t i = 0; i < count; i++)
        {
            size_t offset = (size_t)*--series;
            size_t bytes = (size_t)*--series + size;
            Object** p = (Object**)((char*)o + offset);
            Object** end = (Object**)((char*)p + bytes);
            for (; p < end; p++) f(p);
        }
    }
    else
    {
        // An array of structs: runs of references, and gaps.
        intptr_t offset = ((intptr_t*)mt)[-2];
        uint32_t* items = (uint32_t*)((intptr_t*)mt - 3); // nptrs, skip; the next one is below
        char* p = (char*)o + offset;
        char* end = (char*)o + size - 8;
        while (p < end)
        {
            for (intptr_t i = 0; i > count; i--)
            {
                uint32_t pointers = items[2 * i], skip = items[2 * i + 1];
                for (uint32_t k = 0; k < pointers; k++, p += 8) f((Object**)p);
                p += skip;
            }
        }
    }
}

void Drain()
{
    while (g_stackTop)
    {
        Object* o = g_stack[--g_stackTop];
        bool isOld = EpochOf(o) < g_epoch, found = false;
        ForEachReference(o, [&](Object** p) {
            Object* child = *p;
            if (!child) return;
            g_now->edges++;
            if (!InHeap(child)) return;
            if (isOld && EpochOf(child) == g_epoch)
            {
                g_now->oldToYoungEdges++;
                g_now->oldToYoungObjects += !found;
                found = true;
                g_now->oldToYoungPages += !g_pagesSeen.TestAndSet(((uint64_t)p - HeapBase) / PageSize);
            }
            Visit(child);
        });
    }
}

void AddRoot(Object* o)
{
    if (!o || !InHeap(o)) return;
    if (!g_starts.Get(BitOf(o))) Fail("a root is not an object");
    g_roots.push_back(o);
    Visit(o);
    Drain();
}

void PromoteRoot(Object** p, ScanContext*, uint32_t flags)
{
    Object* o = *p;
    if (!o || !InHeap(o)) return;
    g_now->stackRoots++;
    if (flags & GC_CALL_INTERIOR)
    {
        g_now->interiorRoots++;
        uint64_t bit = BitOf(o);
        uint64_t word = g_starts.words[bit >> 6] & (~0ull >> (63 - (bit & 63)));
        uint64_t i = bit >> 6;
        while (!word)
        {
            if (!i) return;
            word = g_starts.words[--i];
        }
        o = (Object*)(HeapBase + ((i << 6) + 63 - __builtin_clzll(word)) * 8);
    }
    AddRoot(o);
}

// The memory of dead objects must be intact for this (GCSTUDY_KEEP is implied).
void StickyMark()
{
    static uint64_t bytes, afterFull;
    auto visit = [](Object* o) {
        if (!o || !InHeap(o) || g_stickyMarks.TestAndSet(BitOf(o))) return;
        size_t size = o->Size();
        g_now->stickyBytes += size;
        g_now->stickyMarked += size;
        if (o->mt->HasPointers()) g_stack[g_stackTop++] = o;
    };
    auto drain = [&] {
        while (g_stackTop) ForEachReference(g_stack[--g_stackTop], [&](Object** p) { visit(*p); });
    };
    uint64_t words = ((g_top - HeapBase) / 8 + 63) / 64;
    if (g_now->clock < g_stickyFrom || bytes >= g_sticky * afterFull)
    {
        memcpy(g_stickyMarks.words, g_marks.words, words * 8);
        bytes = afterFull = g_now->stickyBytes = g_now->stickyMarked = g_now->liveBytes;
        g_now->stickyFull = 1;
        return;
    }
    g_now->stickyBytes = bytes;
    // Old objects on a card with a store. An object can begin before its card: a card marks the place of the store, or, for a
    // large one, any part of it.
    std::vector<Object*> old;
    for (uint64_t w = 0; w < words; w++)
        for (uint64_t bits = g_stickyMarks.words[w]; bits; bits &= bits - 1)
        {
            Object* o = (Object*)(HeapBase + (w * 64 + __builtin_ctzll(bits)) * 8);
            if (!o->mt->HasPointers()) continue;
            uint64_t start = (uint64_t)o - 8 - HeapBase, end = start + o->Size() - 1;
            for (uint64_t card = start / 2048; card <= end / 2048; card++)
                if (((uint32_t*)g_cards)[card])
                {
                    old.push_back(o);
                    break;
                }
        }
    for (Object* o : old)
    {
        g_now->stickyMarked += std::min<size_t>(o->Size(), 2048);
        ForEachReference(o, [&](Object** p) { visit(*p); });
        drain();
    }
    for (Object* o : g_roots)
    {
        visit(o);
        drain();
    }
    bytes = g_now->stickyBytes;
}

void CloseContext(gc_alloc_context* context)
{
    ThreadState* thread = (ThreadState*)context->gc_reserved_1;
    if (thread && thread->chunk != ~0ull)
    {
        Chunk& chunk = g_chunks[thread->chunk];
        chunk.end = (uint64_t)context->alloc_ptr - 8;
        uint64_t unused = (uint64_t)context->alloc_limit - (uint64_t)context->alloc_ptr;
        g_clock -= unused;
        context->alloc_bytes -= unused;
        thread->chunk = ~0ull;
    }
    context->alloc_ptr = context->alloc_limit = nullptr;
}

// Writes down the objects that were allocated since the last time.
void WalkNewChunks()
{
    for (; g_walkedChunks < g_chunkCount; g_walkedChunks++)
    {
        Chunk& chunk = g_chunks[g_walkedChunks];
        bool recorded = (chunk.start / RegionSize) % g_sampling == 0;
        chunk.firstObj = g_objCount;
        g_now->newBytes += chunk.end - chunk.start;
        for (uint64_t p = chunk.start; p < chunk.end;)
        {
            Object* o = (Object*)(p + 8);
            size_t size = o->Size();
            g_starts.Set(BitOf(o));
            g_now->newObjects++;
            if (recorded)
            {
                if (size >= 1ull << 29) Fail("object too large");
                uint32_t padding = o->mt->HasComponentSize() ? -(o->mt->baseSize + o->mt->componentSize * *(uint32_t*)(o + 1)) & 7 : 0;
                g_objs[g_objCount++] = {(uint32_t)(size / 8), padding, 0, 0, g_typeTable->Find(o->mt), Alive};
                chunk.count++;
            }
            p += size;
        }
    }
}

void NoteHeader(Obj& obj, uint32_t header)
{
    if ((header & (IsHash | IsHashOrIndex)) == (IsHash | IsHashOrIndex)) obj.hash = 1;
    else if (header & ~(FinalizerRun | 0x20000000)) obj.sync = 1;
}

// Finds what has died; or, at the end of the process, only looks at the headers.
void WriteDeaths(bool traced)
{
    for (uint64_t c = 0; c < g_walkedChunks; c++)
    {
        Chunk& chunk = g_chunks[c];
        if (!chunk.count) continue;
        uint64_t p = chunk.start + 8;
        for (uint32_t i = 0; i < chunk.count; i++)
        {
            Obj& obj = g_objs[chunk.firstObj + i];
            Object* o = (Object*)p;
            size_t size = obj.size8 * 8ull;
            p += size;
            if (obj.death != Alive) continue;
            if (!traced) NoteHeader(obj, o->Header());
            else if (!g_marks.Get(BitOf(o)))
            {
                NoteHeader(obj, o->Header());
                obj.death = g_epoch;
                if (g_poison) memset((char*)o - 8, 0xDD, size);
            }
        }
    }
}

void FreePages()
{
    uint64_t pages = (g_top - HeapBase) / PageSize, first = 0;
    for (uint64_t page = 0; page <= pages; page++)
    {
        bool frees = page < pages && !g_pagesLive.Get(page) && !g_pagesFreed.Get(page);
        if (frees)
        {
            g_pagesFreed.Set(page);
            continue;
        }
        if (page > first) madvise((void*)(HeapBase + first * PageSize), (page - first) * PageSize, MADV_DONTNEED);
        first = page + 1;
    }
    g_pagesLive.Clear(pages);
}

void WriteAll(int file, const void* data, uint64_t bytes, uint64_t offset)
{
    for (uint64_t done = 0; done < bytes;)
    {
        ssize_t n = pwrite(file, (const char*)data + done, std::min<uint64_t>(bytes - done, 1 << 30), offset + done);
        if (n <= 0) Fail("cannot write");
        done += n;
    }
}

void WriteImage()
{
    char path[4096];
    snprintf(path, sizeof path, "%s.image", g_out);
    int file = open(path, O_CREAT | O_TRUNC | O_WRONLY, 0644);
    if (file < 0) Fail(path);
    ImageHeader header{};
    memcpy(header.magic, "GCIMAGE1", 8);
    header.trace = g_epoch;
    header.heapStart = HeapBase;
    header.heapEnd = (g_top + PageSize - 1) / PageSize * PageSize;
    uint64_t low = ~0ull, high = 0;
    for (TypeInfo& type : g_types)
    {
        low = std::min(low, type.address + g_exeBase);
        high = std::max(high, type.address + g_exeBase);
    }
    header.typesStart = low / PageSize * PageSize - PageSize;
    header.typesEnd = high / PageSize * PageSize + 2 * PageSize;
    header.roots = g_roots.size();
    header.liveObjects = g_now->liveObjects;
    header.liveBytes = g_now->liveBytes;
    header.rootsOffset = PageSize;
    header.bitmapOffset = header.rootsOffset + (g_roots.size() * 8 + PageSize) / PageSize * PageSize;
    uint64_t bitmapBytes = (header.heapEnd - HeapBase) / 64;
    header.typesOffset = header.bitmapOffset + (bitmapBytes + PageSize) / PageSize * PageSize;
    header.heapOffset = header.typesOffset + header.typesEnd - header.typesStart;
    WriteAll(file, &header, sizeof header, 0);
    WriteAll(file, g_roots.data(), g_roots.size() * 8, header.rootsOffset);
    WriteAll(file, g_marks.words, bitmapBytes, header.bitmapOffset);
    // The description of the last type may be the end of the mapping.
    for (uint64_t p = header.typesStart; p < header.typesEnd; p += PageSize)
        if (pwrite(file, (void*)p, PageSize, header.typesOffset + p - header.typesStart) < 0) break;
    uint64_t end = 0; // of the objects seen so far
    for (uint64_t page = HeapBase; page < header.heapEnd; page += PageSize)
    {
        uint64_t* words = g_marks.words + (page - HeapBase) / 512;
        bool live = end > page;
        for (int i = 0; i < 8; i++)
        {
            if (!words[i]) continue;
            live = true;
            Object* last = (Object*)(page + i * 512 + (63 - __builtin_clzll(words[i])) * 8);
            end = std::max(end, (uint64_t)last - 8 + last->Size());
        }
        // The header of an object can be at the end of the page before its bit.
        if (page + PageSize < header.heapEnd && g_marks.words[(page + PageSize - HeapBase) / 512] & 1) live = true;
        if (live) WriteAll(file, (void*)page, PageSize, header.heapOffset + page - HeapBase);
    }
    if (ftruncate(file, header.heapOffset + header.heapEnd - HeapBase)) Fail(path);
    close(file);
}

void ReadStores(TraceInfo& info);

void Trace(bool induced)
{
    bool cooperative = g_ee->EnablePreemptiveGC();
    g_gcLock.lock();
    if (!g_stopped && (induced || g_clock - g_lastTrace >= g_interval))
    {
        g_ee->SuspendEE(SUSPEND_FOR_GC);
        uint64_t start = Now();
        g_traces.push_back({});
        g_now = &g_traces.back();
        g_ee->GcStartWork(2, 2);
        g_ee->GcEnumAllocContexts([](gc_alloc_context* context, void*) { CloseContext(context); }, nullptr);
        g_now->clock = g_lastTrace = g_clock;
        g_now->induced = induced;
        g_now->nanos = start - g_startNanos - g_traceNanos;
        ReadStores(*g_now);
        WalkNewChunks();
        CountCards();
        g_marks.Clear((g_top - HeapBase) / 8);
        g_pagesSeen.Clear((g_top - HeapBase) / PageSize);
        g_roots.clear();

        ScanContext context;
        context.promotion = true;
        context.thread_number = 0;
        context.thread_count = 1;
        g_ee->BeforeGcScanRoots(2, false, false);
        g_ee->GcScanRoots(PromoteRoot, 2, 2, &context);
        g_ee->AfterGcScanRoots(2, 2, &context);
        for (size_t i = g_nextToFinalize; i < g_toFinalize.size(); i++) AddRoot(g_toFinalize[i]);
        ForEachHandle([](Handle& h) {
            g_now->handles[h.type]++;
            if (h.type == HNDTYPE_STRONG || h.type == HNDTYPE_PINNED || h.type == HNDTYPE_VARIABLE || h.type == HNDTYPE_ASYNCPINNED || h.type == HNDTYPE_SIZEDREF
                || h.type == HNDTYPE_CROSSREFERENCE || (h.type == HNDTYPE_REFCOUNTED && h.object && g_ee->RefCountedHandleCallbacks(h.object)))
                AddRoot(h.object);
        });
        auto dependents = [] {
            for (bool again = true; again;)
            {
                again = false;
                ForEachHandle([&](Handle& h) {
                    if (h.type != HNDTYPE_DEPENDENT || !h.object || !h.second || !IsMarked(h.object) || IsMarked(h.second)) return;
                    AddRoot(h.second);
                    again = true;
                });
            }
        };
        dependents();
        ForEachHandle([](Handle& h) {
            if ((h.type == HNDTYPE_WEAK_SHORT || h.type == HNDTYPE_WEAK_INTERIOR_POINTER) && h.object && !IsMarked(h.object)) h.object = nullptr;
        });
        // Objects with a finalizer live until it has run.
        g_now->finalizable = g_finalizable.size();
        size_t kept = 0, queued = g_toFinalize.size();
        for (Object* o : g_finalizable)
        {
            if (IsMarked(o)) g_finalizable[kept++] = o;
            else if (o->Header() & FinalizerRun) o->Header() &= ~FinalizerRun;
            else if (!g_ee->EagerFinalized(o)) g_toFinalize.push_back(o);
        }
        g_finalizable.resize(kept);
        g_now->finalizableDead = g_toFinalize.size() - queued;
        for (size_t i = queued; i < g_toFinalize.size(); i++) AddRoot(g_toFinalize[i]);
        dependents();
        ForEachHandle([](Handle& h) {
            if (h.type == HNDTYPE_STRONG || h.type == HNDTYPE_PINNED || !h.object || IsMarked(h.object)) return;
            h.object = h.second = nullptr;
        });
        if (g_sticky) StickyMark();
        memset(g_cards, 0, (g_top - HeapBase) / 512);
        g_now->oldBytes = g_now->liveBytes - g_now->newLiveBytes;
        g_liveBytes = g_now->liveBytes;
        if (g_now->clock >= g_imageAt)
        {
            g_imageAt = ~0ull;
            WriteImage();
        }
        WriteDeaths(true);
        if (g_free) FreePages();
        g_epoch++;
        if (g_epoch == Alive - 1) Fail("too many traces");
        bool finalizes = g_nextToFinalize < g_toFinalize.size();
        g_ee->GcDone(2);
        g_now->traceNanos = Now() - start;
        g_traceNanos += g_now->traceNanos;
        g_ee->RestartEE(true);
        if (finalizes) g_ee->EnableFinalization(true);
    }
    g_gcLock.unlock();
    if (cooperative) g_ee->DisablePreemptiveGC();
}

void WriteLog()
{
    if (!g_out || g_stopped) return;
    g_gcLock.lock();
    g_ee->SuspendEE(SUSPEND_FOR_GC);
    g_traces.push_back({});
    g_now = &g_traces.back();
    g_ee->GcEnumAllocContexts([](gc_alloc_context* context, void*) { CloseContext(context); }, nullptr);
    g_now->clock = g_clock;
    g_now->nanos = Now() - g_startNanos - g_traceNanos;
    ReadStores(*g_now);
    WalkNewChunks();
    WriteDeaths(false);
    ForEachHandle([](Handle& h) { g_now->handles[h.type]++; });
    g_now->finalizable = g_finalizable.size();
    g_stopped = true;
    LogHeader header{};
    memcpy(header.magic, "GCSTUDY1", 8);
    header.objects = g_objCount;
    header.chunks = g_chunkCount;
    header.traces = g_traces.size();
    header.types = g_types.size();
    header.interval = g_interval;
    header.heapBase = HeapBase;
    header.sampling = g_sampling;
    for (segment_info& segment : g_frozen)
    {
        uint64_t p = (uint64_t)segment.pvMem + segment.ibFirstObject, end = (uint64_t)segment.pvMem + segment.ibAllocated;
        header.frozenBytes += segment.ibAllocated;
        while (p + 8 < end && ((Object*)p)->mt)
        {
            header.frozenObjects++;
            p += ((Object*)p)->Size();
        }
    }
    char path[4096];
    snprintf(path, sizeof path, "%s.log", g_out);
    int file = open(path, O_CREAT | O_TRUNC | O_WRONLY, 0644);
    if (file < 0) Fail(path);
    uint64_t offset = 0;
    auto write = [&](const void* data, uint64_t bytes) {
        WriteAll(file, data, bytes, offset);
        offset += bytes;
    };
    write(&header, sizeof header);
    write(g_objs, g_objCount * sizeof(Obj));
    write(g_chunks, g_chunkCount * sizeof(Chunk));
    write(g_traces.data(), g_traces.size() * sizeof(TraceInfo));
    write(g_types.data(), g_types.size() * sizeof(TypeInfo));
    close(file);
    // The other threads stay stopped: the process ends.
}

// ---- Counting stores: the write barriers of the program are replaced by these

struct alignas(64) Counters { uint64_t stores, oldToYoung, null, moves, movedRefs, outside; };
Counters g_counters[64];

void ReadStores(TraceInfo& info)
{
    for (Counters& c : g_counters)
    {
        info.stores += c.stores;
        info.storesOldToYoung += c.oldToYoung;
        info.storesNull += c.null;
        info.bulkMoves += c.moves;
        info.bulkRefs += c.movedRefs;
        info.checkedStoresOutside += c.outside;
    }
}

// They must keep all registers that the program does not expect to change.
#define BARRIER __attribute__((no_caller_saved_registers, target("general-regs-only"), noinline))
#define ADD(counter, n) __atomic_fetch_add(&counters.counter, n, __ATOMIC_RELAXED)
#define MY_COUNTERS Counters& counters = g_counters[(uintptr_t)__builtin_frame_address(0) >> 23 & 63]

BARRIER void CountingAssign(Object** location, Object* value)
{
    __atomic_store_n(location, value, __ATOMIC_RELEASE);
    MY_COUNTERS;
    uint64_t at = (uint64_t)location - HeapBase, to = (uint64_t)value - HeapBase;
    if (at >= HeapReserve)
    {
        ADD(outside, 1);
        return;
    }
    ADD(stores, 1);
    if (g_epochOf[at / ChunkSize] < g_epoch && !g_cards[at / 512]) g_cards[at / 512] = 1;
    if (!value) ADD(null, 1);
    else if (to < HeapReserve && g_epochOf[to / ChunkSize] == g_epoch && g_epochOf[at / ChunkSize] < g_epoch) ADD(oldToYoung, 1);
}

void CountingBulkMove(void* to, const void* from, size_t bytes)
{
    uint64_t *d = (uint64_t*)to, count = bytes / 8;
    const uint64_t* s = (const uint64_t*)from;
    if (d == s || !count) return;
    if (d > s && d < s + count)
        for (uint64_t i = count; i-- > 0;) __atomic_store_n(d + i, s[i], __ATOMIC_RELAXED);
    else
        for (uint64_t i = 0; i < count; i++) __atomic_store_n(d + i, s[i], __ATOMIC_RELAXED);
    if (!InHeap(to)) return;
    uint64_t at = (uint64_t)to - HeapBase;
    if (g_epochOf[at / ChunkSize] < g_epoch)
        for (uint64_t card = at / 512; card <= (at + bytes - 1) / 512; card++) g_cards[card] = 1;
    MY_COUNTERS;
    ADD(moves, 1);
    ADD(movedRefs, count);
}

// Writes a jump to target over the start of a function of the program.
void Replace(uint64_t offset, void* target)
{
    uint8_t* code = (uint8_t*)(g_exeBase + offset);
    uint8_t* page = (uint8_t*)((uintptr_t)code & ~(PageSize - 1));
    if (mprotect(page, 2 * PageSize, PROT_READ | PROT_WRITE | PROT_EXEC)) Fail("cannot change the code");
    uint8_t jump[13] = {0x49, 0xBB, 0, 0, 0, 0, 0, 0, 0, 0, 0x41, 0xFF, 0xE3}; // mov r11, target; jmp r11
    memcpy(jump + 2, &target, 8);
    memcpy(code, jump, sizeof jump);
    mprotect(page, 2 * PageSize, PROT_READ | PROT_EXEC);
}

// ---- Allocation

uint64_t NewChunk(ThreadState* thread, uint64_t size)
{
    uint64_t space = (size + ChunkSize - 1) / ChunkSize * ChunkSize;
    if (space > RegionSize / 2)
    {
        uint64_t start = g_top;
        g_top += (space + RegionSize - 1) / RegionSize * RegionSize;
        return start;
    }
    if (thread->region + space > thread->regionEnd)
    {
        thread->region = g_top;
        g_top += RegionSize;
        thread->regionEnd = g_top;
        if (g_top > HeapBase + HeapReserve) Fail("out of address space");
    }
    uint64_t start = thread->region;
    thread->region += space;
    return start;
}

ThreadState* NewThread()
{
    ThreadState* thread = new ThreadState();
    thread->id = (uint8_t)std::min<uint32_t>(g_threads++, 255);
    pthread_attr_t attributes;
    void* low;
    size_t size;
    pthread_getattr_np(pthread_self(), &attributes);
    pthread_attr_getstack(&attributes, &low, &size);
    pthread_attr_destroy(&attributes);
    thread->stackHigh = (uintptr_t)low + size;
    return thread;
}

Object* Allocate(gc_alloc_context* context, size_t size, uint32_t flags)
{
    size = std::max<size_t>((size + 7) & ~(size_t)7, 24);
    if (g_interval && g_clock - g_lastTrace >= g_interval) Trace(false);
    Object* result;
    if (context->alloc_ptr && context->alloc_ptr + size <= context->alloc_limit)
    {
        result = (Object*)context->alloc_ptr;
        context->alloc_ptr += size;
    }
    else
    {
        Holder h(g_allocLock);
        ThreadState*& thread = (ThreadState*&)context->gc_reserved_1;
        if (!thread) thread = NewThread();
        bool own = size > ChunkSize / 4; // does not end the chunk of the small ones
        if (!own) CloseContext(context);
        uint64_t bytes = own ? size : ChunkSize;
        uint64_t start = NewChunk(thread, bytes);
        for (uint64_t p = start; p < start + bytes; p += ChunkSize) g_epochOf[(p - HeapBase) / ChunkSize] = g_epoch;
        Chunk& chunk = g_chunks[g_chunkCount];
        chunk = {start, start + bytes, g_clock, 0, 0, g_epoch, thread->id, FindPhase(thread->stackHigh)};
        result = (Object*)(start + 8);
        g_clock += bytes;
        if (own) context->alloc_bytes_uoh += bytes;
        else
        {
            context->alloc_bytes += bytes - 8;
            g_clock -= 8;
            thread->chunk = g_chunkCount;
            context->alloc_ptr = (uint8_t*)result + size;
            context->alloc_limit = (uint8_t*)(start + bytes);
        }
        g_chunkCount++;
    }
    if (flags & GC_ALLOC_FINALIZE)
    {
        Holder h(g_finalLock);
        g_finalizable.push_back(result);
    }
    return result;
}

// ---- What the runtime sees

pthread_mutex_t g_waitMutex = PTHREAD_MUTEX_INITIALIZER;
pthread_cond_t g_waitCondition = PTHREAD_COND_INITIALIZER;
bool g_mustWait;
std::atomic<bool> g_inProgress;

void SetMustWait(bool value)
{
    pthread_mutex_lock(&g_waitMutex);
    g_mustWait = value;
    if (!value) pthread_cond_broadcast(&g_waitCondition);
    pthread_mutex_unlock(&g_waitMutex);
}

class Handles : public IGCHandleStore, public IGCHandleManager
{
public:
    void Uproot() override {}
    bool ContainsHandle(OBJECTHANDLE) override { return true; }
    OBJECTHANDLE CreateHandleOfType(Object* o, HandleType type) override { return (OBJECTHANDLE)NewHandle(o, type); }
    OBJECTHANDLE CreateHandleOfType(Object* o, HandleType type, int) override { return (OBJECTHANDLE)NewHandle(o, type); }
    OBJECTHANDLE CreateHandleWithExtraInfo(Object* o, HandleType type, void* extra) override { return (OBJECTHANDLE)NewHandle(o, type, nullptr, extra); }
    OBJECTHANDLE CreateDependentHandle(Object* o, Object* second) override { return (OBJECTHANDLE)NewHandle(o, HNDTYPE_DEPENDENT, second); }

    bool Initialize() override { return true; }
    void Shutdown() override {}
    IGCHandleStore* GetGlobalHandleStore() override { return this; }
    IGCHandleStore* CreateHandleStore() override { return nullptr; }
    void DestroyHandleStore(IGCHandleStore*) override {}
    OBJECTHANDLE CreateGlobalHandleOfType(Object* o, HandleType type) override { return (OBJECTHANDLE)NewHandle(o, type); }
    OBJECTHANDLE CreateDuplicateHandle(OBJECTHANDLE h) override { return (OBJECTHANDLE)NewHandle(((Handle*)h)->object, ((Handle*)h)->type, ((Handle*)h)->second, ((Handle*)h)->extra); }
    void DestroyHandleOfType(OBJECTHANDLE h, HandleType) override { FreeHandle(h); }
    void DestroyHandleOfUnknownType(OBJECTHANDLE h) override { FreeHandle(h); }
    void SetExtraInfoForHandle(OBJECTHANDLE h, HandleType, void* extra) override { ((Handle*)h)->extra = extra; }
    void* GetExtraInfoFromHandle(OBJECTHANDLE h) override { return ((Handle*)h)->extra; }
    void StoreObjectInHandle(OBJECTHANDLE h, Object* o) override { __atomic_store_n(&((Handle*)h)->object, o, __ATOMIC_RELEASE); }
    bool StoreObjectInHandleIfNull(OBJECTHANDLE h, Object* o) override { return !InterlockedCompareExchangeObjectInHandle(h, o, nullptr); }
    void SetDependentHandleSecondary(OBJECTHANDLE h, Object* o) override { ((Handle*)h)->second = o; }
    Object* GetDependentHandleSecondary(OBJECTHANDLE h) override { return ((Handle*)h)->second; }
    Object* InterlockedCompareExchangeObjectInHandle(OBJECTHANDLE h, Object* o, Object* expected) override
    {
        __atomic_compare_exchange_n(&((Handle*)h)->object, &expected, o, false, __ATOMIC_SEQ_CST, __ATOMIC_SEQ_CST);
        return expected;
    }
    HandleType HandleFetchType(OBJECTHANDLE h) override { return (HandleType)((Handle*)h)->type; }
    void TraceRefCountedHandles(HANDLESCANPROC, uintptr_t, uintptr_t) override {}
};

class Heap : public IGCHeap
{
    int latency = 1;

public:
    bool IsValidSegmentSize(size_t) override { return true; }
    bool IsValidGen0MaxSize(size_t) override { return true; }
    size_t GetValidSegmentSize(bool) override { return RegionSize; }
    void SetReservedVMLimit(size_t) override {}
    void WaitUntilConcurrentGCComplete() override {}
    bool IsConcurrentGCInProgress() override { return false; }
    void TemporaryEnableConcurrentGC() override {}
    void TemporaryDisableConcurrentGC() override {}
    bool IsConcurrentGCEnabled() override { return false; }
    HRESULT WaitUntilConcurrentGCCompleteAsync(int) override { return S_OK; }

    size_t GetNumberOfFinalizable() override { return g_toFinalize.size() - g_nextToFinalize; }
    Object* GetNextFinalizable() override
    {
        Holder h(g_finalLock);
        return g_nextToFinalize < g_toFinalize.size() ? g_toFinalize[g_nextToFinalize++] : nullptr;
    }

    void GetMemoryInfo(uint64_t* highLoad, uint64_t* available, uint64_t* load, uint64_t* heapSize, uint64_t* fragmented, uint64_t* committed, uint64_t* promoted,
                       uint64_t* pinned, uint64_t* finalizing, uint64_t* index, uint32_t* generation, uint32_t* pausePercent, bool* compacting, bool* concurrent,
                       uint64_t* generations, uint64_t* pauses, int) override
    {
        uint64_t memory = (uint64_t)sysconf(_SC_PHYS_PAGES) * PageSize;
        *highLoad = memory / 10 * 9;
        *available = memory;
        *load = memory / 4;
        *heapSize = *committed = *promoted = g_liveBytes;
        *fragmented = *pinned = *finalizing = 0;
        *index = g_epoch;
        *generation = 2;
        *pausePercent = 0;
        *compacting = *concurrent = false;
        memset(generations, 0, 5 * 4 * 8);
        memset(pauses, 0, 2 * 8);
    }
    uint32_t GetMemoryLoad() override { return 25; }
    int GetGcLatencyMode() override { return latency; }
    int SetGcLatencyMode(int mode) override { latency = mode; return 0; }
    int GetLOHCompactionMode() override { return 1; }
    void SetLOHCompactionMode(int) override {}
    bool RegisterForFullGCNotification(uint32_t, uint32_t) override { return false; }
    bool CancelFullGCNotification() override { return false; }
    int WaitForFullGCApproach(int) override { return wait_full_gc_na; }
    int WaitForFullGCComplete(int) override { return wait_full_gc_na; }
    unsigned WhichGeneration(Object*) override { return 2; }
    int CollectionCount(int, int) override { return g_epoch; }
    int StartNoGCRegion(uint64_t, bool, uint64_t, bool) override { return start_no_gc_success; }
    int EndNoGCRegion() override { return end_no_gc_success; }
    size_t GetTotalBytesInUse() override { return g_liveBytes + g_clock - g_lastTrace; }
    uint64_t GetTotalAllocatedBytes() override { return g_clock; }
    HRESULT GarbageCollect(int, bool, int) override { if (g_interval) Trace(true); return S_OK; }
    unsigned GetMaxGeneration() override { return 2; }
    void SetFinalizationRun(Object* o) override { __atomic_fetch_or(&o->Header(), FinalizerRun, __ATOMIC_SEQ_CST); }
    bool RegisterForFinalization(int, Object* o) override
    {
        if (o->Header() & FinalizerRun)
        {
            __atomic_fetch_and(&o->Header(), ~FinalizerRun, __ATOMIC_SEQ_CST);
            return true;
        }
        Holder h(g_finalLock);
        g_finalizable.push_back(o);
        return true;
    }
    int GetLastGCPercentTimeInGC() override { return 0; }
    size_t GetLastGCGenerationSize(int) override { return g_liveBytes; }

    HRESULT Initialize() override
    {
        static uint32_t cards[16];
        WriteBarrierParameters barrier{};
        barrier.operation = WriteBarrierOp::Initialize;
        barrier.is_runtime_suspended = true;
        barrier.card_table = barrier.card_bundle_table = cards;
        barrier.lowest_address = barrier.highest_address = (uint8_t*)~0ull; // otherwise copies of arrays would mark cards
        barrier.ephemeral_low = barrier.ephemeral_high = (uint8_t*)~0ull; // nothing is ever young
        if (Setting("GCSTUDY_CARDS"))
        {
            // All of the heap is young, so that each store of a reference marks a card, as a collector with generations would
            // need it. Nobody reads the cards: this is to measure what that costs. A byte per 2 KB, and one per 2 MB.
            barrier.card_table = (uint32_t*)(Reserve<uint8_t>(HeapReserve >> 11) - (HeapBase >> 11));
            barrier.card_bundle_table = (uint32_t*)(Reserve<uint8_t>(HeapReserve >> 21) - (HeapBase >> 21));
            barrier.lowest_address = barrier.ephemeral_low = (uint8_t*)HeapBase;
            barrier.highest_address = barrier.ephemeral_high = (uint8_t*)(HeapBase + HeapReserve);
        }
        g_ee->StompWriteBarrier(&barrier);
        return S_OK;
    }
    bool IsPromoted(Object* o) override { return IsMarked(o); }
    bool IsHeapPointer(void* p, bool) override { return InHeap(p); }
    unsigned GetCondemnedGeneration() override { return 2; }
    bool IsGCInProgressHelper(bool) override { return g_inProgress; }
    unsigned GetGcCount() override { return g_epoch; }
    bool IsThreadUsingAllocationContextHeap(gc_alloc_context*, int) override { return true; }
    bool IsEphemeral(Object*) override { return false; }
    uint32_t WaitUntilGCComplete(bool) override
    {
        pthread_mutex_lock(&g_waitMutex);
        while (g_mustWait) pthread_cond_wait(&g_waitCondition, &g_waitMutex);
        pthread_mutex_unlock(&g_waitMutex);
        return 0;
    }
    void FixAllocContext(gc_alloc_context* context, void*, void*) override
    {
        if (!context->gc_reserved_1) return;
        Holder h(g_allocLock);
        CloseContext(context);
    }
    size_t GetCurrentObjSize() override { return g_liveBytes; }
    void SetGCInProgress(bool value) override { g_inProgress = value; }
    bool RuntimeStructuresValid() override { return true; }
    void SetSuspensionPending(bool) override {}
    void SetYieldProcessorScalingFactor(float) override {}
    void Shutdown() override {}
    size_t GetLastGCStartTime(int) override { return 0; }
    size_t GetLastGCDuration(int) override { return 0; }
    size_t GetNow() override { return Now() / 1000000; }

    Object* Alloc(gc_alloc_context* context, size_t size, uint32_t flags) override { return Allocate(context, size, flags); }
    void PublishObject(uint8_t*) override {}
    void SetWaitForGCEvent() override { SetMustWait(false); }
    void ResetWaitForGCEvent() override { SetMustWait(true); }
    bool IsLargeObject(Object*) override { return false; }
    void ValidateObjectMember(Object*) override {}
    Object* NextObj(Object*) override { return nullptr; }
    Object* GetContainingObject(void*, bool) override { return nullptr; }

    void DiagWalkObject(Object*, walk_fn, void*) override {}
    void DiagWalkObject2(Object*, walk_fn2, void*) override {}
    void DiagWalkHeap(walk_fn, void*, int, bool) override {}
    void DiagWalkSurvivorsWithType(void*, record_surv_fn, void*, walk_surv_type, int) override {}
    void DiagWalkFinalizeQueue(void*, fq_walk_fn) override {}
    void DiagScanFinalizeQueue(fq_scan_fn, ScanContext*) override {}
    void DiagScanHandles(handle_scan_fn, int, ScanContext*) override {}
    void DiagScanDependentHandles(handle_scan_fn, int, ScanContext*) override {}
    void DiagDescrGenerations(gen_walk_fn, void*) override {}
    void DiagTraceGCSegments() override {}
    void DiagGetGCSettings(EtwGCSettingsInfo*) override {}
    bool StressHeap(gc_alloc_context*) override { return false; }

    segment_handle RegisterFrozenSegment(segment_info* info) override
    {
        Holder h(g_allocLock);
        g_frozen.push_back(*info);
        return (segment_handle)g_frozen.size();
    }
    void UnregisterFrozenSegment(segment_handle) override {}
    bool IsInFrozenSegment(Object* o) override
    {
        for (segment_info& s : g_frozen)
            if ((uint64_t)o - (uint64_t)s.pvMem < s.ibAllocated) return true;
        return false;
    }
    void ControlEvents(GCEventKeyword, GCEventLevel) override {}
    void ControlPrivateEvents(GCEventKeyword, GCEventLevel) override {}
    unsigned int GetGenerationWithRange(Object*, uint8_t**, uint8_t**, uint8_t**) override { return 2; }
    int64_t GetTotalPauseDuration() override { return 0; }
    void EnumerateConfigurationValues(void*, ConfigurationValueFunc) override {}
    void UpdateFrozenSegment(segment_handle h, uint8_t* allocated, uint8_t* committed) override
    {
        segment_info& s = g_frozen[(size_t)h - 1];
        s.ibAllocated = allocated - (uint8_t*)s.pvMem;
        s.ibCommit = committed - (uint8_t*)s.pvMem;
    }
    int RefreshMemoryLimit() override { return refresh_success; }
    enable_no_gc_region_callback_status EnableNoGCRegionCallback(NoGCRegionCallbackFinalizerWorkItem*, uint64_t) override { return not_started; }
    FinalizerWorkItem* GetExtraWorkForFinalization() override { return nullptr; }
    uint64_t GetGenerationBudget(int) override { return g_interval; }
    size_t GetLOHThreshold() override { return ~(size_t)0 >> 1; }
    void DiagWalkHeapWithACHandling(walk_fn, void*, int, bool) override {}
    void NullBridgeObjectsWeakRefs(size_t, void*) override {}
};

} // namespace

extern "C" __attribute__((visibility("default"))) void GC_VersionInfo(VersionInfo* info)
{
    info->MajorVersion = GC_INTERFACE_MAJOR_VERSION;
    info->MinorVersion = GC_INTERFACE_MINOR_VERSION;
    info->BuildVersion = 0;
    info->Name = "gcstudy";
}

extern "C" __attribute__((visibility("default"))) HRESULT GC_Initialize(IGCToCLR* ee, IGCHeap** heap, IGCHandleManager** handles, GcDacVars*)
{
    g_ee = ee;
    dl_iterate_phdr([](dl_phdr_info* info, size_t, void*) { g_exeBase = info->dlpi_addr; return 1; }, nullptr);
    g_out = Setting("GCSTUDY_OUT");
    if (const char* s = Setting("GCSTUDY_INTERVAL_MB")) g_interval = (uint64_t)(atof(s) * (1 << 20));
    if (const char* s = Setting("GCSTUDY_SAMPLE")) g_sampling = atoi(s);
    if (const char* s = Setting("GCSTUDY_IMAGE_MB")) g_imageAt = (uint64_t)(atof(s) * (1 << 20));
    if (const char* s = Setting("GCSTUDY_PHASES")) LoadPhases(s);
    if (const char* s = Setting("GCSTUDY_STICKY")) g_sticky = atof(s);
    if (const char* s = Setting("GCSTUDY_STICKY_FROM_MB")) g_stickyFrom = (uint64_t)(atof(s) * (1 << 20));
    g_free = Setting("GCSTUDY_FREE");
    g_poison = !g_free && !g_sticky && !Setting("GCSTUDY_KEEP");

    Reserve<char>(HeapReserve, HeapBase);
    if (Setting("GCSTUDY_HUGE")) madvise((void*)HeapBase, HeapReserve, MADV_HUGEPAGE);
    g_chunks = Reserve<Chunk>(HeapReserve / 256);
    g_objs = Reserve<Obj>(HeapReserve / 8);
    g_epochOf = Reserve<uint16_t>(HeapReserve / ChunkSize * 2);
    g_cards = Reserve<uint8_t>(HeapReserve / 512);
    g_marks.Init(HeapReserve / 8);
    g_stickyMarks.Init(HeapReserve / 8);
    g_starts.Init(HeapReserve / 8);
    g_pagesLive.Init(HeapReserve / PageSize);
    g_pagesFreed.Init(HeapReserve / PageSize);
    g_pagesSeen.Init(HeapReserve / PageSize);
    g_stack = Reserve<Object*>(1ull << 38);
    g_typeTable = new TypeTable();
    g_traces.reserve(65536);
    g_startNanos = Now();

    // Offsets of RhpAssignRef, RhpCheckedAssignRef and RhBulkMoveWithWriteBarrier in the executable.
    unsigned long long assign, checkedAssign, bulk;
    if (const char* s = Setting("GCSTUDY_BARRIERS"); s && sscanf(s, "%llx,%llx,%llx", &assign, &checkedAssign, &bulk) == 3)
    {
        Replace(assign, (void*)CountingAssign);
        Replace(checkedAssign, (void*)CountingAssign);
        Replace(bulk, (void*)CountingBulkMove);
    }
    atexit(WriteLog); // later than the constructors of this library, so it runs before their opposites
    static Heap theHeap;
    static Handles theHandles;
    *heap = &theHeap;
    *handles = &theHandles;
    return S_OK;
}
