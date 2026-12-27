// The heap: where objects are, which memory is free, and how threads get it.
//
//   small objects (up to 16 KB): blocks of 32 KB. A thread fills a "run": a whole block, or a gap between objects that survived a
//       collection. Within a run, allocating means adding to a pointer.
//   large objects: runs of 4 KB pages of their own.
//
// Objects never move. Nothing is written into them, either: what the collector knows is in tables beside the heap.
//
//   bitmap     one bit for every 8 bytes. After a collection: the objects that were alive. Between collections also the first
//              object of each run. So the object that an address belongs to can always be found (see findObject).
//   used       one bit for every 16 bytes: an object that survived the last collection is there. A row of zeros is a gap.
//   liveBytes  of each block, one count per marking thread.
//
// (Without "used", a thread that recycles a block would have to read the size of each live object. That took more time than the
// collections themselves.)
#pragma once
#include "os.h"

static constexpr size_t BlockShift = 15, BlockSize = (size_t)1 << BlockShift;
static constexpr size_t WordsPerBlock = BlockSize / 8 / 64; // of the bitmap
static constexpr size_t UsedShift = 4, UsedWordsPerBlock = (BlockSize >> UsedShift) / 64;
static constexpr size_t PageShift = 12, PageSize = (size_t)1 << PageShift;
/// Memory for which there is one byte that says whether a reference was stored there. .NET's barrier has 2 KB; ours is in link/barriers.S.
#ifdef TSSHARP_NO_BARRIERS
static constexpr size_t CardShift = 9;
#else
static constexpr size_t CardShift = 11;
#endif
static constexpr size_t BundleShift = 21; // the same for 2 MB
/// .NET's own barrier for Windows does not set them. So with it, all collections look at everything.
#if defined(_WIN32) && !defined(TSSHARP_NO_BARRIERS)
static constexpr bool HasBundles = false;
#else
static constexpr bool HasBundles = true;
#endif
static constexpr size_t LargestSmallObject = 16 << 10;
/// The last bytes of each block stay free if objects have no header. Compiled code holds references to the beginning of an object, as the base of a thread's
/// static fields, for as long as a thread waits. Without headers, that is also the end of the object before, which could be meant (foundRoot).
/// The object with the static fields is often the first of a block, and the other one then the last of a block that has nothing to do with it.
static constexpr size_t BlockTail = HeaderSize ? 0 : 16;
/// Where the last object can end in a gap that ends here.
ALWAYS_INLINE uint8_t* limitOf(uint8_t* end) { return (uintptr_t)end & (BlockSize - 1) ? end : end - BlockTail; }

/// The large one is as large. Both are smaller where the system counts address space (Heap::isLimited).
static constexpr size_t SmallSpaceSize = (size_t)1 << 38;

struct Settings {
    bool epsilon;       // never collect
    double growth;      // collect after live x growth bytes have been allocated,
    double root;        // instead: after root x the square root of what is alive, both in MB,
    size_t limit;       // or when the heap has reached this size, whichever is later,
    size_t memory;      // that the heap may use: three quarters of what the machine or the container has
    size_t minBudget;   // but never before this many bytes
    bool hints;         // whether to listen when the program says that a project has ended
    bool hugeTables;    // 2 MB pages for the bitmap and the map of used memory, once the heap is large
    size_t minGarbage;  // it says that a project has ended: collect only if this much was allocated, or twice as much together with what is alive since the last one (isWorthIt)
    size_t releaseFrom; // large objects in used memory: from this size on, give the memory back instead of clearing it
    size_t firstBudget; // before the first collection
    size_t minGap;      // smaller gaps are not used, in bytes
    size_t largestTiny; // larger objects need not fit into the current gap: they go to a block of their own kind, and the gap stays in use
    size_t minFree;     // blocks with less than this free are left alone
    int threads;        // that mark
    int verify;         // 1: check the heap and poison free memory, 2: also print
    bool checkCards;    // before a partial collection: is there a card for each reference from an old object to a new one?
    int stats;          // 1: totals at the end, 2: each collection
    bool keepsMemory;   // use up the memory that the process already has before collecting again
    int repeat;         // mark that many times more, to measure it
    bool sticky;        // collect only what is new, most of the time,
    size_t stickyFrom;  // once this many bytes are alive
    double fullGrowth;       // a full one when what counts as alive is this many times what the last full one found
    double partialGrowth;    // a partial collection after live x this,
    size_t minPartialBudget; // but not before this many bytes
    bool aging;              // in a server: partial collections, for which an object is old when it has survived two collections
    double mostGaps;         // but gaps come before empty blocks when they are this share of what is alive
    size_t spare;            // then: free memory that stays with the process, gaps included, in bytes
};
extern Settings settings;

struct LargeObject {
    uint8_t* start; // null: this entry is not in use
    uint32_t pages;
    std::atomic<uint8_t> marked;
    uint8_t wasMarked; // the same after the collection before. Only with settings.aging
    Object* object() { return (Object*)(start + HeaderSize); }
};

/// What a thread allocates from, besides the run in its gc_alloc_context.
struct ThreadHeap {
    ThreadHeap* next; // of all
    /// The first objects of all runs since the last collection. Their bits are not marks, and a partial collection must tell them apart.
    List<uint8_t*> runs;
    uint8_t* gap;      // where to look for the next one, in the block that the thread recycles
    uint8_t* blockEnd; // of that block, or null
    uint8_t* mediumStart;
    uint8_t* mediumEnd;
    uint8_t* spare;    // what was left of a block for medium objects: the next run
    uint8_t* spareEnd;
    uint8_t* mediumGap;    // where to look for the next gap for a medium object, in a block with gaps
    uint8_t* mediumGapEnd; // of that block, or null
    size_t mediumLimit;    // larger ones were looked for in vain
    // What it has added to Heap::sinceCollection and Heap::total. Passed on in portions: these are common to all threads.
    intptr_t since, total;
    void reset() {
        gap = blockEnd = spare = spareEnd = mediumGap = mediumGapEnd = nullptr;
        mediumLimit = ~(size_t)0;
    }
};

/// What allocation costs outside of collections, in ticks of the CPU's clock. Only counted with TSGC_STATS.
struct Costs {
    std::atomic<uint64_t> slow, walking, clearing, large; // slow: all of allocate, the others are parts of it
    std::atomic<uint64_t> runs, cleared;                  // number of runs, bytes set to zero
};
extern Costs costs;

struct Timed {
    std::atomic<uint64_t>& sum;
    uint64_t begin;
    explicit Timed(std::atomic<uint64_t>& s) : sum(s), begin(settings.stats ? __builtin_ia32_rdtsc() : 0) {}
    ~Timed() { if (begin) sum.fetch_add(__builtin_ia32_rdtsc() - begin, std::memory_order_relaxed); }
};

/// Which blocks and which part of the tables have memory. Only a question on Windows (NeedsCommit, windows/memory.cpp).
#ifdef _WIN32
extern std::atomic<size_t> committedBlocks;
bool commitMoreBlocks(size_t count);
/// The first so many blocks, and what the tables have for them. False: there is no memory.
ALWAYS_INLINE bool commitBlocks(size_t count) { return LIKELY(count <= committedBlocks.load(std::memory_order_acquire)) || commitMoreBlocks(count); }
/// Blocks from here on will not be used before commitBlocks is called for them again.
void forgetBlocksFrom(size_t block);
/// Pages for a large object, and what the tables have for them. Under Heap::largeLock.
bool commitLarge(uint8_t* at, size_t size);
/// Those for aging, right after they were reserved: as much as the others have.
bool commitTablesBefore();
#else
inline bool commitBlocks(size_t) { return true; }
inline void forgetBlocksFrom(size_t) {}
inline bool commitLarge(uint8_t*, size_t) { return true; }
inline bool commitTablesBefore() { return true; }
#endif

struct Heap {
    uint8_t* start;             // of the small space; the large one follows
    size_t smallSize, heapSize; // of the small one, and of both
    bool isLimited;             // these are less than what link/barriers.S expects
    std::atomic<uint64_t>* bitmap;
    uint8_t* clean;       // per block: not 0 if its memory was given back to the system since it was last used, so that it reads as zero
    std::atomic<uint64_t>* used;
    uint32_t* pageOwners; // per page of the large space: the index of the LargeObject + 1, or 0

    std::atomic<size_t> frontier; // blocks from here on have never been used
    // Made by the sweep, used up by the threads: blocks with gaps first, then free ones, then new ones.
    List<uint32_t> recycled, free;
    std::atomic<size_t> nextRecycled, nextFree;
    // Blocks with gaps in which there was no room for another medium object: these come first.
    List<uint32_t> searched;
    std::atomic<size_t> searchedCount;
    Lock searchedLock;

    LargeObject* large;
    size_t largeCount;
    List<uint32_t> largeUnused; // entries
    struct Span { uint8_t* start; size_t pages; bool isZero; };
    List<Span> largeFree; // by address, never two that touch
    uint8_t* largeFrontier;
    size_t largeBytes;
    Lock largeLock;

    uint8_t* cards;   // set by the write barrier: a reference was stored there. Biased: index it with address >> CardShift
    uint8_t* bundles; // there may be a card that is set. Index it with address >> BundleShift
    bool usesCards;   // whether all stores of references are recorded
    // For aging (collect.cpp, ageTables), otherwise null: bitmap and used after the collection before the last one, and the cards from before the last one.
    std::atomic<uint64_t>* bitmapBefore;
    std::atomic<uint64_t>* usedMapBefore;
    uint8_t* cardsBefore;
    uint8_t* bundlesBefore;
    bool hasBefore; // whether the two maps are there. After idling they are not
    ThreadHeap* threads;
    Lock threadsLock;
    List<uint8_t*> runsOfEndedThreads;

    std::atomic<size_t> sinceCollection; // bytes given to threads
    size_t budget;                       // at how many of them to collect
    size_t emptyFirst;                   // aging: so many of the free blocks come before those with gaps. What dies together with the next edit gets blocks of its own
    size_t usedBefore;                   // its size after the last one
    std::atomic<size_t> total;           // bytes given to threads since the start

    bool initialize();
    void computeBudget();
    bool contains(const void* p) const { return (size_t)((const uint8_t*)p - start) < heapSize; }
    uint8_t* largeStart() const { return start + smallSize; }
    bool isLarge(const void* p) const { return (const uint8_t*)p >= largeStart(); }
    uint8_t* blockStart(size_t block) const { return start + (block << BlockShift); }
    size_t blockOf(const void* p) const { return (size_t)((const uint8_t*)p - start) >> BlockShift; }
    LargeObject* largeAt(const void* p) const {
        uint32_t owner = pageOwners[(size_t)((const uint8_t*)p - largeStart()) >> PageShift];
        return owner ? &large[owner - 1] : nullptr;
    }

    void setBit(const void* object) {
        size_t offset = (size_t)((const uint8_t*)object - start);
        bitmap[offset >> 9].fetch_or((uint64_t)1 << ((offset >> 3) & 63), std::memory_order_relaxed);
    }
    bool isMarked(const Object* object) const {
        size_t offset = (size_t)((const uint8_t*)object - start);
        if (offset >= heapSize) return true; // not ours: part of the program, always alive
        if (offset >= smallSize) {
            LargeObject* l = largeAt(object);
            return l && l->marked.load(std::memory_order_relaxed);
        }
        return bitmap[offset >> 9].load(std::memory_order_relaxed) >> ((offset >> 3) & 63) & 1;
    }

    /// How many blocks may be looked at. After a failure to get memory, frontier can be further than there is any.
    size_t blocksInUse() const {
        size_t blocks = frontier.load(std::memory_order_relaxed);
#ifdef _WIN32
        size_t most = committedBlocks.load(std::memory_order_relaxed);
#else
        size_t most = smallSize >> BlockShift;
#endif
        return blocks > most ? most : blocks;
    }
    /// Values of clean: never used, or given back.
    static constexpr uint8_t New = 1, GivenBack = NeedsCommit ? 2 : 1;
    /// Before a block is used again.
    bool commitBlock(size_t block) const { return !NeedsCommit || clean[block] != GivenBack || commit(blockStart(block), BlockSize); }

    bool isDue() const { return sinceCollection.load(std::memory_order_relaxed) >= budget; }
    /// Returns null if a collection is due (unless it is forbidden) or the address space is used up.
    Object* allocate(gc_alloc_context* context, size_t size, uint32_t flags, bool mayCollect);
    /// The quick way for the usual case, called without leaving compiled code (link/alloc.S): a small object, and the next gap is in the same
    /// block. Returns null if it is not that simple.
    ALWAYS_INLINE Object* allocateInGap(gc_alloc_context* context, size_t size);
    /// Bytes that the program has allocated since the start.
    size_t totalAllocated();
    /// Passes on what threads have counted. When all are stopped.
    void collectCounts();
    Object* findObject(const void* address);
    /// The last object with a bit that begins at or before an address, in the same block; or null.
    uint8_t* previousBit(const uint8_t* p) const;
    /// Behind an object that has a bit: up to where objects without one can follow it. Null if it survived a collection: then none can.
    uint8_t* endOfRun(const uint8_t* found) const;
    bool isUsed(const uint8_t* p) const {
        size_t offset = (size_t)(p - start);
        return used[offset >> (UsedShift + 6)].load(std::memory_order_relaxed) >> ((offset >> UsedShift) & 63) & 1;
    }
    /// The first 16 bytes at or after from whose bit has this value; or end. In one block.
    template <bool Value> uint8_t* nextUsed(uint8_t* from, uint8_t* end) const {
        size_t unit = (size_t)(from - start) >> UsedShift, last = (size_t)(end - start) >> UsedShift, word = unit >> 6;
        if (from >= end) return end;
        uint64_t bits = used[word].load(std::memory_order_relaxed);
        bits = (Value ? bits : ~bits) & (~(uint64_t)0 << (unit & 63));
        while (!bits) {
            if (++word << 6 >= last) return end;
            bits = used[word].load(std::memory_order_relaxed);
            if (!Value) bits = ~bits;
        }
        return start + (((word << 6) + (size_t)__builtin_ctzll(bits)) << UsedShift);
    }
    /// The first object at or after an address, but before end, whose bit is set; or null.
    uint8_t* nextBit(const uint8_t* from, const uint8_t* end) const;

    /// Gives up the run of a thread, or its block for medium objects.
    void leaveRun(gc_alloc_context* context);
    void leaveMedium(ThreadHeap* thread);
    ThreadHeap* threadHeap(gc_alloc_context* context);
    void endThread(gc_alloc_context* context);
    /// Takes the bits of the first objects of runs away: what is left are the objects that survived the last collection.
    void clearRunBits();
    /// Before that, so that restoreRuns can take it back: which of them are single objects in gaps, whose memory is marked as used.
    void rememberOwnGaps();
    void restoreRuns();
    List<uint8_t*> ownGaps;
    void clearUsed(uint8_t* at, size_t size);
    void forgetRuns();
    void addLargeFree(uint8_t* at, size_t pages, bool isZero) { largeFree.add({at, pages, isZero}); }
    void sortLargeFree();

private:
    bool hasEmpty() const { return UNLIKELY(emptyFirst) && nextFree.load(std::memory_order_relaxed) < emptyFirst; }
    bool nextRun(gc_alloc_context* context, ThreadHeap* thread, size_t size, bool mayCollect);
    void count(ThreadHeap* thread, size_t size);
    bool takeRecycledBlock(uint32_t& block, bool isMedium);
    uint8_t* gapForMedium(ThreadHeap* thread, size_t size);
    bool nextGap(ThreadHeap* thread, size_t size, uint8_t*& from, uint8_t*& to);
    bool takeFreeBlock(uint32_t& block, bool mayCollect);
    void openRun(ThreadHeap* thread, uint8_t* from, uint8_t* to, bool isZero);
    Object* allocateLarge(size_t size, bool mustBeZero, bool mayCollect);
    LargeObject* takeLarge(size_t size, bool& isZero, bool mayCollect);
};
extern Heap heap;
