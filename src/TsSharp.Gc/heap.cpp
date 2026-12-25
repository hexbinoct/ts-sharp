#include "heap.h"

Heap heap;
Settings settings;

bool Heap::initialize() {
    start = reserve(HeapSize, (size_t)1 << 21);
    bitmap = (std::atomic<uint64_t>*)reserve(SmallSpaceSize / 64, PageSize);
    lines = reserve(SmallSpaceSize >> LineShift, PageSize);
    clean = reserve(SmallSpaceSize >> BlockShift, PageSize);
    pageOwners = (uint32_t*)reserve((LargeSpaceSize >> PageShift) * sizeof(uint32_t), PageSize);
    large = (LargeObject*)reserve((LargeSpaceSize / LargestSmallObject) * sizeof(LargeObject), PageSize);
    if (!start || !bitmap || !lines || !clean || !pageOwners || !large) return false;
    largeFrontier = largeStart();
    return true;
}

ThreadHeap* Heap::threadHeap(gc_alloc_context* context) {
    auto thread = (ThreadHeap*)context->gc_reserved_1;
    if (UNLIKELY(!thread)) {
        thread = (ThreadHeap*)malloc(sizeof(ThreadHeap));
        if (!thread) fail("out of memory for a thread");
        thread->reset();
        context->gc_reserved_1 = thread;
    }
    return thread;
}

void Heap::leaveRun(gc_alloc_context* context) {
    // The runtime computes what a thread has allocated as alloc_bytes - (alloc_limit - alloc_ptr).
    context->alloc_bytes -= context->alloc_limit - context->alloc_ptr;
    context->alloc_ptr = context->alloc_limit = nullptr;
}

bool Heap::findHole(uint32_t block, uint32_t& line, uint32_t minLines, uint32_t& end) {
    const uint8_t* marks = lines + block * LinesPerBlock;
    uint32_t i = line;
    while (i < LinesPerBlock) {
        while (i < LinesPerBlock && marks[i] != Free) i++;
        uint32_t from = i;
        while (i < LinesPerBlock && marks[i] == Free) i++;
        if (i - from >= minLines) {
            line = from;
            end = i;
            return true;
        }
    }
    return false;
}

/// Lines become Fresh, memory zero, and the first object can be found.
void Heap::openRun(uint8_t* from, uint8_t* to, bool isZero) {
    if (!isZero) memset(from, 0, to - from);
    memset(lines + ((from - start) >> LineShift), Fresh, (to - from) >> LineShift);
    setBit(from + HeaderSize);
    size_t size = to - from;
    sinceCollection.fetch_add(size, std::memory_order_relaxed);
    total.fetch_add(size, std::memory_order_relaxed);
}

bool Heap::takeFreeBlock(uint32_t& block) {
    if (nextFree.load(std::memory_order_relaxed) < free.count) {
        size_t i = nextFree.fetch_add(1, std::memory_order_relaxed);
        if (i < free.count) {
            block = free[i];
            return true;
        }
    }
    size_t fresh = frontier.fetch_add(1, std::memory_order_relaxed);
    if (fresh >= SmallSpaceSize >> BlockShift) return false;
    clean[fresh] = 1;
    block = (uint32_t)fresh;
    return true;
}

/// Gives the thread a new run in which an object of this size (at most LargestTinyObject) fits.
bool Heap::nextRun(gc_alloc_context* context, ThreadHeap* thread, size_t size) {
    leaveRun(context);
    uint32_t minLines = (uint32_t)(((size > settings.minHole ? size : settings.minHole) + LineSize - 1) >> LineShift);
    uint32_t block = thread->block, from = thread->line, to = 0;
    bool isZero = false;
    while (true) {
        if (block != ThreadHeap::None && findHole(block, from, minLines, to)) break;
        if (nextRecycled.load(std::memory_order_relaxed) < recycled.count) {
            size_t i = nextRecycled.fetch_add(1, std::memory_order_relaxed);
            if (i < recycled.count) {
                block = recycled[i];
                from = 0;
                continue;
            }
        }
        if (!takeFreeBlock(block)) return false;
        isZero = clean[block];
        clean[block] = 0;
        from = 0;
        to = LinesPerBlock;
        break;
    }
    thread->block = block;
    thread->line = to;
    uint8_t* memory = blockStart(block);
    uint8_t* first = memory + from * LineSize;
    uint8_t* end = memory + to * LineSize;
    openRun(first, end, isZero);
    context->alloc_ptr = first + HeaderSize;
    // An object at p takes the memory from p - HeaderSize to p - HeaderSize + size, so the limit can be a header further.
    context->alloc_limit = end + HeaderSize;
    context->alloc_bytes += end - first;
    return true;
}

Object* Heap::allocate(gc_alloc_context* context, size_t size, bool mayCollect, bool& isDue) {
    isDue = false;
    if (size <= LargestSmallObject) {
        uint8_t* at = context->alloc_ptr;
        if (at && size <= (size_t)(context->alloc_limit - at)) {
            context->alloc_ptr = at + size;
            return (Object*)at;
        }
    }
    if (mayCollect && sinceCollection.load(std::memory_order_relaxed) >= budget) {
        isDue = true;
        return nullptr;
    }
    if (size > LargestSmallObject) {
        Object* object = allocateLarge(size);
        if (object) context->alloc_bytes_uoh += size;
        return object;
    }
    ThreadHeap* thread = threadHeap(context);
    if (size > LargestTinyObject) {
        if ((size_t)(thread->mediumEnd - thread->mediumStart) < size) {
            uint32_t block;
            if (!takeFreeBlock(block)) return nullptr;
            thread->mediumStart = blockStart(block);
            thread->mediumEnd = thread->mediumStart + BlockSize;
            openRun(thread->mediumStart, thread->mediumEnd, clean[block]);
            clean[block] = 0;
        }
        auto object = (Object*)(thread->mediumStart + HeaderSize);
        thread->mediumStart += size;
        context->alloc_bytes += size;
        return object;
    }
    if (!nextRun(context, thread, size)) return nullptr;
    uint8_t* at = context->alloc_ptr;
    context->alloc_ptr = at + size;
    return (Object*)at;
}

Object* Heap::allocateLarge(size_t size) {
    size_t pages = (size + PageSize - 1) >> PageShift;
    if (pages > LargeSpaceSize >> PageShift) return nullptr;
    Locked locked(largeLock);
    uint8_t* at = nullptr;
    for (size_t i = 0; i < largeFree.count; i++) {
        Span& span = largeFree[i];
        if (span.pages < pages) continue;
        at = span.start;
        span.start += pages << PageShift;
        span.pages -= pages; // The sweep drops the empty ones.
        break;
    }
    if (!at) {
        if (pages << PageShift > (size_t)(start + HeapSize - largeFrontier)) return nullptr;
        at = largeFrontier;
        largeFrontier += pages << PageShift;
    }
    uint32_t index = largeUnused.count ? largeUnused.pop() : (uint32_t)largeCount++;
    LargeObject& entry = large[index];
    entry.pages = (uint32_t)pages;
    entry.marked.store(0, std::memory_order_relaxed);
    entry.start = at;
    size_t page = (size_t)(at - largeStart()) >> PageShift;
    for (size_t i = 0; i < pages; i++) pageOwners[page + i] = index + 1;
    largeBytes += pages << PageShift;
    sinceCollection.fetch_add(pages << PageShift, std::memory_order_relaxed);
    total.fetch_add(size, std::memory_order_relaxed);
    return entry.object();
}

void Heap::sortLargeFree() {
    qsort(largeFree.items, largeFree.count, sizeof(Span), [](const void* a, const void* b) {
        auto x = (const Span*)a, y = (const Span*)b;
        return x->start < y->start ? -1 : x->start > y->start;
    });
    size_t kept = 0;
    for (size_t i = 0; i < largeFree.count; i++) {
        Span span = largeFree[i];
        if (!span.pages) continue;
        if (kept) {
            Span& last = largeFree[kept - 1];
            if (last.start + (last.pages << PageShift) == span.start) {
                last.pages += span.pages;
                continue;
            }
        }
        largeFree[kept++] = span;
    }
    if (kept) {
        Span& last = largeFree[kept - 1];
        if (last.start + (last.pages << PageShift) == largeFrontier) {
            largeFrontier = last.start;
            kept--;
        }
    }
    largeFree.count = kept;
}

/// The object that an address is in, or null. Works between collections, and at the start of one until marks are cleared.
/// The address may be anything: some parts of the stack are searched for what only looks like a reference.
Object* Heap::findObject(const void* address) {
    if (!contains(address)) return nullptr;
    auto p = (uint8_t*)address;
    if (isLarge(p)) {
        LargeObject* l = largeAt(p);
        if (!l) return nullptr;
        Object* object = l->object();
        return p >= (uint8_t*)object && object->type && p < l->start + object->size() ? object : nullptr;
    }
    size_t block = blockOf(p);
    if (block >= frontier.load(std::memory_order_relaxed)) return nullptr;
    // The last set bit that is not behind the address, in this block: no run is longer than one.
    size_t offset = (size_t)(p - start), first = block * WordsPerBlock, word = offset >> 9;
    uint64_t bits = bitmap[word].load(std::memory_order_relaxed) & (~(uint64_t)0 >> (63 - ((offset >> 3) & 63)));
    while (!bits) {
        if (word == first) return nullptr;
        bits = bitmap[--word].load(std::memory_order_relaxed);
    }
    uint8_t* found = start + (word << 9) + ((63 - __builtin_clzll(bits)) << 3);
    uint8_t* end = blockStart(block + 1);
    bool isRun = lines[(found - HeaderSize - start) >> LineShift] == Fresh;
    // Objects of a run follow each other without gaps up to where the thread is now. From there on, memory is zero. If only 8 bytes
    // are left, the next object would begin on a line that is not Fresh.
    while (true) {
        auto object = (Object*)found;
        if (!object->type) return nullptr;
        uint8_t* next = found + object->size();
        if (p < next - HeaderSize) return object;
        if (!isRun || next >= end || next > p || lines[(next - start) >> LineShift] != Fresh) return nullptr;
        found = next;
    }
}
