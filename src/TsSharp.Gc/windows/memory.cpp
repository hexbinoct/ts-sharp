// Windows: which part of the heap and of its tables is committed.
//
// The heap reserves 512 GB, and tables for all of it. Both are used from their start on. So of each, one row of bytes from the start is committed, and
// becomes longer in portions, for all of them together: with 8 MB more of blocks come 128 KB of the bitmap, 64 KB of the map of used memory, 256 bytes for
// "clean" and 16 KB of cards. That is a few calls for 256 blocks, and one comparison for each block (Heap::commitBlocks).
//
// Tables never become shorter. Blocks do: what a collection gives back is decommitted, and committed again when a thread takes the block.
#include "../mark.h"

std::atomic<size_t> committedBlocks;

static constexpr size_t Portion = ((size_t)8 << 20) >> BlockShift;
static Lock s_blocksLock;
static size_t s_tableBlocks; // The tables for these are committed.

// For large objects, under Heap::largeLock.
static size_t s_largePages; // of the large space, whose tables are committed
static size_t s_largeEntries;
static uint8_t* s_largeCommitted; // From Heap::largeFrontier up to here, memory is committed.
static uint8_t* s_largeFrontier;  // as it was after the last call

static bool commitPart(void* table, size_t each, size_t from, size_t to) { return commit((uint8_t*)table + from * each, (to - from) * each); }

/// Whether there is a table for all of the heap (interface.cpp).
static bool hasCards() {
#ifdef TSSHARP_NO_BARRIERS
    return settings.sticky;
#else
    return true; // .NET's own functions that copy arrays always write there.
#endif
}

/// Two tables for a part of the heap, by address.
static bool commitCards(uint8_t* cards, uint8_t* from, uint8_t* to) {
    return !cards || commit(cards + ((uintptr_t)from >> CardShift), (to - from) >> CardShift);
}

bool commitMoreBlocks(size_t count) {
    Locked locked(s_blocksLock);
    size_t from = committedBlocks.load(std::memory_order_relaxed);
    if (count <= from) return true; // Another thread was faster.
    size_t to = (count + Portion - 1) / Portion * Portion;
    if (to > heap.smallSize >> BlockShift) to = heap.smallSize >> BlockShift;
    if (to > s_tableBlocks) {
        size_t first = s_tableBlocks;
        uint8_t *start = heap.blockStart(first), *end = heap.blockStart(to);
        if (!commitPart((void*)heap.bitmap, WordsPerBlock * sizeof(uint64_t), first, to) || !commitPart((void*)heap.used, UsedWordsPerBlock * sizeof(uint64_t), first, to) ||
            !commitPart(heap.clean, 1, first, to) || (hasCards() && !commitCards(heap.cards, start, end)) || !commitCards(heap.cardsBefore, start, end)) return false;
        if (heap.bitmapBefore && (!commitPart((void*)heap.bitmapBefore, WordsPerBlock * sizeof(uint64_t), first, to) ||
            !commitPart((void*)heap.usedMapBefore, UsedWordsPerBlock * sizeof(uint64_t), first, to))) return false;
        s_tableBlocks = to;
    }
    if (!commitPart(heap.start, BlockSize, from, to)) {
        to = count; // At the end of memory, only what is needed.
        if (!commitPart(heap.start, BlockSize, from, to)) return false;
    }
    committedBlocks.store(to, std::memory_order_release);
    // 32 MB: there will probably be a collection. Small programs end without any, and need no more threads.
    if (to >= ((size_t)32 << 20) >> BlockShift) launchMarkingThreads();
    return true;
}

void forgetBlocksFrom(size_t block) {
    size_t committed = committedBlocks.load(std::memory_order_relaxed);
    if (block >= committed) return;
    giveBack(heap.blockStart(block), (committed - block) << BlockShift);
    committedBlocks.store(block, std::memory_order_relaxed);
}

bool commitLarge(uint8_t* at, size_t size) {
    size_t pages = (size_t)(at + size - heap.largeStart()) >> PageShift;
    if (pages > s_largePages) {
        size_t portion = ((size_t)16 << 20) >> PageShift, to = (pages + portion - 1) / portion * portion;
        if (to > heap.smallSize >> PageShift) to = heap.smallSize >> PageShift;
        uint8_t *start = heap.largeStart() + (s_largePages << PageShift), *end = heap.largeStart() + (to << PageShift);
        if (!commitPart(heap.pageOwners, sizeof(uint32_t), s_largePages, to) || (hasCards() && !commitCards(heap.cards, start, end)) ||
            !commitCards(heap.cardsBefore, start, end)) return false;
        s_largePages = to;
    }
    if (heap.largeCount == s_largeEntries) { // The object may need a new entry.
        constexpr size_t more = 4096;
        if (!commitPart(heap.large, sizeof(LargeObject), s_largeEntries, s_largeEntries + more)) return false;
        s_largeEntries += more;
    }
    if (at != heap.largeFrontier) return commit(at, size); // Some of it may have been given back.
    // New memory, 4 MB at a time. A sweep that has moved the frontier back has given back what was there.
    if (at < s_largeFrontier) s_largeCommitted = at;
    uint8_t* end = at + size;
    if (end > s_largeCommitted) {
        uint8_t *from = s_largeCommitted > at ? s_largeCommitted : at, *to = end + ((size_t)4 << 20), *last = heap.start + heap.heapSize;
        if (to > last) to = last;
        if (!commit(from, to - from) && !commit(from, (to = end) - from)) return false;
        s_largeCommitted = to;
    }
    s_largeFrontier = end;
    return true;
}

bool commitTablesBefore() {
    return commitPart((void*)heap.bitmapBefore, WordsPerBlock * sizeof(uint64_t), 0, s_tableBlocks) &&
        commitPart((void*)heap.usedMapBefore, UsedWordsPerBlock * sizeof(uint64_t), 0, s_tableBlocks) &&
        commitCards(heap.cardsBefore, heap.start, heap.blockStart(s_tableBlocks)) &&
        commitCards(heap.cardsBefore, heap.largeStart(), heap.largeStart() + (s_largePages << PageShift)) &&
        commit(heap.bundlesBefore + ((uintptr_t)heap.start >> BundleShift), heap.heapSize >> BundleShift);
}
