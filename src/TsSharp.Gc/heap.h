// The heap: where objects are, which memory is free, and how threads get it.
//
//   small objects (up to 16 KB): blocks of 32 KB, made of lines of 128 bytes. A thread fills a "run": a whole block, or a hole
//       of free lines between objects that survived a collection. Within a run, allocating means adding to a pointer.
//   large objects: runs of 4 KB pages of their own.
//
// Objects never move. Nothing is written into them, either: what the collector knows is in tables beside the heap.
//
//   bitmap  one bit for every 8 bytes. After a collection: the objects that were alive. Between collections also the first
//           object of each run. So the object that an address belongs to can always be found (see findObject).
//   lines   one byte per line: Free, Live (an object that survived is on it) or Fresh (given to a thread since then).
#pragma once
#include "os.h"

static constexpr size_t BlockShift = 15, BlockSize = (size_t)1 << BlockShift;
static constexpr size_t LineShift = 7, LineSize = (size_t)1 << LineShift;
static constexpr size_t LinesPerBlock = BlockSize / LineSize;
static constexpr size_t WordsPerBlock = BlockSize / 8 / 64; // of the bitmap
static constexpr size_t PageShift = 12, PageSize = (size_t)1 << PageShift;
static constexpr size_t LargestSmallObject = 16 << 10;
/// Objects above this do not have to fit into the current hole: they get a run in a free block, and the hole stays in use.
static constexpr size_t LargestTinyObject = 1 << 10;

static constexpr size_t SmallSpaceSize = (size_t)1 << 38, LargeSpaceSize = (size_t)1 << 38, HeapSize = SmallSpaceSize + LargeSpaceSize;

enum Line : uint8_t { Free = 0, Live = 1, Fresh = 2 };

struct Settings {
    bool epsilon;       // never collect
    double growth;      // collect after live x growth bytes have been allocated,
    size_t minBudget;   // but not before this many
    size_t firstBudget; // before the first collection
    size_t minHole;     // smaller holes are not used, in bytes
    int threads;        // that mark
    int verify;         // 1: check the heap and poison free memory, 2: also print
    int stats;          // 1: totals at the end, 2: each collection
    int repeat;         // mark that many times more, to measure it
};
extern Settings settings;

struct LargeObject {
    uint8_t* start; // null: this entry is not in use
    uint32_t pages;
    std::atomic<uint8_t> marked;
    Object* object() { return (Object*)(start + HeaderSize); }
};

/// What a thread allocates from, besides the run in its gc_alloc_context.
struct ThreadHeap {
    uint32_t block; // the recycled block in which the thread's run is, or None
    uint32_t line;  // where to look for its next hole
    uint8_t* mediumStart;
    uint8_t* mediumEnd;
    static constexpr uint32_t None = ~0u;
    void reset() { block = None; line = 0; mediumStart = mediumEnd = nullptr; }
};

struct Heap {
    uint8_t* start; // of the small space; the large one follows
    std::atomic<uint64_t>* bitmap;
    uint8_t* lines;
    uint8_t* clean;       // per block: 1 if its memory was given back to the system since it was last used, so that it reads as zero
    uint32_t* pageOwners; // per page of the large space: the index of the LargeObject + 1, or 0

    std::atomic<size_t> frontier; // blocks from here on have never been used
    // Made by the sweep, used up by the threads: recycled blocks first, then free ones, then new ones.
    List<uint32_t> recycled, free;
    std::atomic<size_t> nextRecycled, nextFree;

    LargeObject* large;
    size_t largeCount;
    List<uint32_t> largeUnused; // entries
    struct Span { uint8_t* start; size_t pages; };
    List<Span> largeFree; // by address, never two that touch
    uint8_t* largeFrontier;
    size_t largeBytes;
    Lock largeLock;

    std::atomic<size_t> sinceCollection; // bytes given to threads
    size_t budget;                       // at how many of them to collect
    std::atomic<size_t> total;           // bytes given to threads since the start

    bool initialize();
    bool contains(const void* p) const { return (size_t)((const uint8_t*)p - start) < HeapSize; }
    uint8_t* largeStart() const { return start + SmallSpaceSize; }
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
        if (offset >= HeapSize) return true; // not ours: part of the program, always alive
        if (offset >= SmallSpaceSize) {
            LargeObject* l = largeAt(object);
            return l && l->marked.load(std::memory_order_relaxed);
        }
        return bitmap[offset >> 9].load(std::memory_order_relaxed) >> ((offset >> 3) & 63) & 1;
    }

    /// Returns null if a collection is due (unless it is forbidden) or the address space is used up.
    Object* allocate(gc_alloc_context* context, size_t size, bool mayCollect, bool& isDue);
    Object* findObject(const void* address);

    /// Gives up the run of a thread.
    void leaveRun(gc_alloc_context* context);
    ThreadHeap* threadHeap(gc_alloc_context* context);
    void addLargeFree(uint8_t* at, size_t pages) { largeFree.add({at, pages}); }
    void sortLargeFree();

private:
    bool nextRun(gc_alloc_context* context, ThreadHeap* thread, size_t size);
    bool takeFreeBlock(uint32_t& block);
    bool findHole(uint32_t block, uint32_t& line, uint32_t minLines, uint32_t& end);
    void openRun(uint8_t* from, uint8_t* to, bool isZero);
    Object* allocateLarge(size_t size);
};
extern Heap heap;
