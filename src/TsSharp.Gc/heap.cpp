#include "collect.h"

Heap heap;
Settings settings;
Costs costs;

bool Heap::initialize() {
    // Address space costs nothing, unless the system counts it: ulimit -v, or vm.overcommit_memory = 2.
    size_t size = SmallSpaceSize;
    size_t limit = addressSpaceLimit();
    if (limit != ~(size_t)0) {
        while (size * 4 > limit) size /= 2; // Half of it for everything else.
    }
    // The two spaces have nothing between them, so that no address of something else is taken for one of ours.
    static const char* const s_tooLittle = "the system does not give it enough address space (ulimit -v?)";
    auto tryReserve = [&] {
        if (size < (size_t)64 << 20) fail(s_tooLittle);
        return start = reserve(size * 2, (size_t)1 << 21);
    };
    if (!tryReserve()) {
        do size /= 2;
        while (!tryReserve());
        unreserve(start, size * 2); // That is about all there is. Leave half of it for others.
        size /= 2;
        if (!tryReserve()) fail(s_tooLittle);
    }
    isLimited = size < SmallSpaceSize;
    smallSize = size;
    heapSize = size * 2;
    largeFrontier = largeStart();
    bitmap = (std::atomic<uint64_t>*)reserve(size / 64, (size_t)1 << 21);
    clean = reserve(size >> BlockShift, PageSize);
    used = (std::atomic<uint64_t>*)reserve((size >> UsedShift) / 8, (size_t)1 << 21);
    pageOwners = (uint32_t*)reserve((size >> PageShift) * sizeof(uint32_t), PageSize);
    large = (LargeObject*)reserve((size / LargestSmallObject) * sizeof(LargeObject), PageSize);
    if (!bitmap || !clean || !used || !pageOwners || !large) fail(s_tooLittle);
    return true;
}

void Heap::computeBudget() {
    bool isPartial = usesCards;
    size_t next = collector.count.load() ? (size_t)((double)collector.last.liveBytes * (isPartial ? settings.partialGrowth : settings.growth)) : settings.firstBudget;
    if (collector.count.load() && settings.root > 0) next = (size_t)(settings.root * __builtin_sqrt((double)collector.last.liveBytes * (1 << 20)));
    size_t least = isPartial ? settings.minPartialBudget : settings.minBudget;
    if (next < least) next = least;
    if (isLimited && next > smallSize / 4) next = smallSize / 4;
    // Close to the end of memory, collect more often. But not after each few MB: if more is alive than there should be, that does not help.
    size_t left = settings.memory > usedBefore ? settings.memory - usedBefore : 0, few = (size_t)16 << 20;
    if (few < collector.last.liveBytes / 16) few = collector.last.liveBytes / 16;
    if (next > left) next = left > few ? left : few;
    if (isPartial) {
        budget = next;
        return;
    }
    if (settings.limit > usedBefore && settings.limit - usedBefore > next) next = settings.limit - usedBefore;
    budget = next;
}

#ifdef TSSHARP_LINKED
extern "C" uint8_t* tsgcThreadData();
#endif

ThreadHeap* Heap::threadHeap(gc_alloc_context* context) {
    auto thread = (ThreadHeap*)context->gc_reserved_1;
    if (UNLIKELY(!thread)) {
        thread = (ThreadHeap*)calloc(1, sizeof(ThreadHeap));
        if (!thread) fail("out of memory for a thread");
#ifdef TSSHARP_LINKED // Do alloc.S and barriers.S look where the runtime has this thread's data?
        static_assert(offsetof(gc_alloc_context, alloc_ptr) == 0 && offsetof(gc_alloc_context, alloc_limit) == 8 && offsetof(gc_alloc_context, gc_reserved_2) == 40);
        if ((uint8_t*)context != tsgcThreadData() + 8) fail("the runtime keeps its data in another place than link/alloc.S expects");
#endif
        thread->reset();
        context->gc_reserved_1 = thread;
        Locked locked(threadsLock);
        thread->next = threads;
        threads = thread;
    }
    return thread;
}

void Heap::count(ThreadHeap* thread, size_t size) {
    constexpr size_t Portion = 64 << 10;
    thread->total += size;
    if ((thread->since += size) < (intptr_t)Portion) return;
    sinceCollection.fetch_add(thread->since, std::memory_order_relaxed);
    thread->since = 0;
    total.fetch_add(thread->total, std::memory_order_relaxed);
    thread->total = 0;
}

void Heap::collectCounts() {
    for (ThreadHeap* thread = threads; thread; thread = thread->next) {
        sinceCollection.fetch_add(thread->since, std::memory_order_relaxed);
        total.fetch_add(thread->total, std::memory_order_relaxed);
        thread->since = thread->total = 0;
    }
}

size_t Heap::totalAllocated() {
    Locked locked(threadsLock);
    size_t sum = total.load(std::memory_order_relaxed);
    for (ThreadHeap* thread = threads; thread; thread = thread->next) sum += *(volatile intptr_t*)&thread->total;
    return sum;
}

void Heap::endThread(gc_alloc_context* context) {
    // The rest of its run is free after the next collection. The runtime itself takes it off the sum of what was allocated.
    context->alloc_ptr = context->alloc_limit = nullptr;
    auto thread = (ThreadHeap*)context->gc_reserved_1;
    if (!thread) return;
    context->gc_reserved_1 = nullptr;
    leaveMedium(thread);
    Locked locked(threadsLock);
    sinceCollection.fetch_add(thread->since, std::memory_order_relaxed);
    total.fetch_add(thread->total, std::memory_order_relaxed);
    for (ThreadHeap** p = &threads; *p; p = &(*p)->next) {
        if (*p == thread) {
            *p = thread->next;
            break;
        }
    }
    for (size_t i = 0; i < thread->runs.count; i++) runsOfEndedThreads.add(thread->runs[i]);
    ::free(thread->runs.items);
    ::free(thread);
}

void Heap::clearUsed(uint8_t* at, size_t size) {
    for (size_t unit = (size_t)(at - start) >> UsedShift, last = (size_t)(at + size - 1 - start) >> UsedShift; unit <= last; unit++) {
        auto& word = used[unit >> 6];
        word.store(word.load(std::memory_order_relaxed) & ~((uint64_t)1 << (unit & 63)), std::memory_order_relaxed);
    }
}

void Heap::clearRunBits() {
    auto clear = [this](List<uint8_t*>& runs) {
        for (size_t i = 0; i < runs.count; i++) {
            size_t offset = (size_t)(runs[i] - start);
            auto& word = bitmap[offset >> 9];
            word.store(word.load(std::memory_order_relaxed) & ~((uint64_t)1 << ((offset >> 3) & 63)), std::memory_order_relaxed);
            // gapForMedium has marked its memory as used, too. If it is alive, scan does so again.
            if (isUsed(runs[i] - HeaderSize)) clearUsed(runs[i] - HeaderSize, ((Object*)runs[i])->space());
        }
    };
    for (ThreadHeap* thread = threads; thread; thread = thread->next) clear(thread->runs);
    clear(runsOfEndedThreads);
}

void Heap::rememberOwnGaps() {
    ownGaps.clear();
    auto remember = [this](List<uint8_t*>& runs) {
        for (size_t i = 0; i < runs.count; i++) {
            if (isUsed(runs[i] - HeaderSize)) ownGaps.add(runs[i]);
        }
    };
    for (ThreadHeap* thread = threads; thread; thread = thread->next) remember(thread->runs);
    remember(runsOfEndedThreads);
}

void Heap::restoreRuns() {
    auto restore = [this](List<uint8_t*>& runs) {
        for (size_t i = 0; i < runs.count; i++) setBit(runs[i]);
    };
    for (ThreadHeap* thread = threads; thread; thread = thread->next) restore(thread->runs);
    restore(runsOfEndedThreads);
    for (size_t i = 0; i < ownGaps.count; i++) {
        uint8_t* at = ownGaps[i] - HeaderSize;
        for (size_t unit = (size_t)(at - start) >> UsedShift, last = (size_t)(at + ((Object*)ownGaps[i])->space() - 1 - start) >> UsedShift; unit <= last; unit++) {
            used[unit >> 6].fetch_or((uint64_t)1 << (unit & 63), std::memory_order_relaxed);
        }
    }
}

void Heap::forgetRuns() {
    for (ThreadHeap* thread = threads; thread; thread = thread->next) thread->runs.clear();
    runsOfEndedThreads.clear();
}

void Heap::leaveMedium(ThreadHeap* thread) {
    thread->mediumStart = thread->mediumEnd = nullptr;
}

void Heap::leaveRun(gc_alloc_context* context) {
    // The runtime computes what a thread has allocated as alloc_bytes - (alloc_limit - alloc_ptr).
    size_t unused = context->alloc_limit - context->alloc_ptr;
    context->alloc_bytes -= unused;
    if (auto thread = (ThreadHeap*)context->gc_reserved_1) thread->total -= unused;
    context->alloc_ptr = context->alloc_limit = nullptr;
}

uint8_t* Heap::nextBit(const uint8_t* from, const uint8_t* end) const {
    size_t offset = (size_t)(from - start), last = (size_t)(end - start - 1) >> 9, word = offset >> 9;
    uint64_t bits = bitmap[word].load(std::memory_order_relaxed) & (~(uint64_t)0 << ((offset >> 3) & 63));
    while (!bits) {
        if (word == last) return nullptr;
        bits = bitmap[++word].load(std::memory_order_relaxed);
    }
    return start + (word << 9) + ((size_t)__builtin_ctzll(bits) << 3);
}

/// Goes on in the block that the thread recycles, to the next gap in which the object fits.
bool Heap::nextGap(ThreadHeap* thread, size_t size, uint8_t*& from, uint8_t*& to) {
    Timed timed(costs.walking);
    size_t wanted = size > settings.minGap ? size : settings.minGap;
    uint8_t* end = thread->blockEnd;
    for (uint8_t* at = thread->gap; (at = nextUsed<false>(at, end)) < end;) {
        uint8_t* stop = nextUsed<true>(at, end);
        if (limitOf(stop) >= at + wanted) {
            from = at;
            to = thread->gap = stop;
            return true;
        }
        at = stop;
    }
    thread->blockEnd = nullptr;
    return false;
}

/// Its memory becomes zero, and its first object can be found.
void Heap::openRun(ThreadHeap* thread, uint8_t* from, uint8_t* to, bool isZero) {
    size_t size = to - from;
    if (!isZero) {
        Timed timed(costs.clearing);
        memset(from, 0, size);
        if (settings.stats) costs.cleared.fetch_add(size, std::memory_order_relaxed);
    }
    if (settings.stats) costs.runs.fetch_add(1, std::memory_order_relaxed);
    size_t offset = (size_t)(from + HeaderSize - start);
    auto& word = bitmap[offset >> 9]; // All that this word is about belongs to the thread.
    word.store(word.load(std::memory_order_relaxed) | (uint64_t)1 << ((offset >> 3) & 63), std::memory_order_relaxed);
    if (usesCards) thread->runs.add(from + HeaderSize);
    count(thread, size);
}

/// A run was opened. An object at p takes the memory from p - HeaderSize to p - HeaderSize + size, so the limit can be a header further.
static ALWAYS_INLINE void setLimit(gc_alloc_context* context, ThreadHeap* thread, uint8_t* from, uint8_t* to) {
    uint8_t* limit = limitOf(to);
    thread->total -= to - limit;
    context->alloc_limit = limit + HeaderSize;
    context->alloc_bytes += limit - from;
}

Object* Heap::allocateInGap(gc_alloc_context* context, size_t size) {
    auto thread = (ThreadHeap*)context->gc_reserved_1;
    uint8_t *from, *to;
    if (size > settings.largestTiny || !thread || !thread->blockEnd || (!settings.keepsMemory && isDue()) || !nextGap(thread, size, from, to)) return nullptr;
    leaveRun(context);
    openRun(thread, from, to, false);
    context->gc_reserved_2 = from; // The barrier need not record what is stored into the current run: it is new.
    context->alloc_ptr = from + HeaderSize + size;
    setLimit(context, thread, from, to);
    return (Object*)(from + HeaderSize);
}

/// For link/alloc.S. What it gets is an ee_alloc_context of the runtime: the limit that compiled code compares with, and what the collector knows of.
extern "C" __attribute__((visibility("hidden"))) Object* tsgcNextGap(size_t size, uint8_t** limit) {
    auto context = (gc_alloc_context*)(limit + 1);
    if (*limit != context->alloc_limit) return nullptr; // The runtime samples allocations.
    Object* object = heap.allocateInGap(context, size);
    *limit = context->alloc_limit;
    return object;
}

bool Heap::takeRecycledBlock(uint32_t& block, bool isMedium) {
    if (!isMedium && searchedCount.load(std::memory_order_relaxed)) {
        Locked locked(searchedLock);
        if (searched.count) {
            block = searched.pop();
            searchedCount.store(searched.count, std::memory_order_relaxed);
            return true;
        }
    }
    if (nextRecycled.load(std::memory_order_relaxed) >= recycled.count) return false;
    size_t i = nextRecycled.fetch_add(1, std::memory_order_relaxed);
    if (i >= recycled.count) return false;
    block = recycled[i];
    return true;
}

/// A gap for a single object, or null. It is marked as used at once, so that the thread that gets the block afterwards, for small objects, leaves it
/// alone. For findObject it looks like an object that survived the last collection.
uint8_t* Heap::gapForMedium(ThreadHeap* thread, size_t size) {
    if (size > thread->mediumLimit) return nullptr;
    for (int misses = 0; misses < 16; misses++) {
        uint32_t block;
        if (!thread->mediumGapEnd) {
            if (!takeRecycledBlock(block, true)) return nullptr;
            thread->mediumGap = blockStart(block);
            thread->mediumGapEnd = thread->mediumGap + BlockSize;
        }
        uint8_t* end = thread->mediumGapEnd;
        for (uint8_t* at = thread->mediumGap; (at = nextUsed<false>(at, end)) < end;) {
            uint8_t* stop = nextUsed<true>(at, end);
            if (limitOf(stop) < at + size) {
                at = stop;
                continue;
            }
            uint8_t* next = thread->mediumGap = at + ((size + 15) & ~(size_t)15);
            for (size_t unit = (size_t)(at - start) >> UsedShift, last = (size_t)(next - start) >> UsedShift; unit < last; unit++) {
                auto& word = used[unit >> 6];
                word.store(word.load(std::memory_order_relaxed) | (uint64_t)1 << (unit & 63), std::memory_order_relaxed);
            }
            return at;
        }
        block = (uint32_t)blockOf(end - 1);
        thread->mediumGapEnd = nullptr;
        Locked locked(searchedLock);
        searched.add(block);
        searchedCount.store(searched.count, std::memory_order_relaxed);
    }
    thread->mediumLimit = size - 1;
    return nullptr;
}

bool Heap::takeFreeBlock(uint32_t& block, bool mayCollect) {
    if (nextFree.load(std::memory_order_relaxed) < free.count) {
        size_t i = nextFree.fetch_add(1, std::memory_order_relaxed);
        if (i < free.count) {
            block = free[i];
            return commitBlock(block);
        }
    }
    if (mayCollect && isDue()) return false;
    size_t fresh = frontier.fetch_add(1, std::memory_order_relaxed);
    if (fresh >= smallSize >> BlockShift || !commitBlocks(fresh + 1)) return false;
    // Memory comes from the system in pages of 2 MB, if the program has asked for them. Several threads that begin with a new one at the same
    // time would each get and clear one, and only one of them would be used. So one thread touches it before the others come.
    constexpr size_t PerPage = ((size_t)2 << 20) >> BlockShift;
    if (settings.keepsMemory && fresh % PerPage == PerPage / 2 && fresh + PerPage < smallSize >> BlockShift) {
        // Another thread may have been faster and use it already: so this writes nothing, but is a write to the processor.
        touch(blockStart(fresh + PerPage / 2));
    }
    clean[fresh] = New;
    block = (uint32_t)fresh;
    return true;
}

/// Gives the thread a new run in which an object of this size (at most settings.largestTiny) fits.
bool Heap::nextRun(gc_alloc_context* context, ThreadHeap* thread, size_t size, bool mayCollect) {
    uint8_t *first, *end;
    while (true) {
        if (thread->blockEnd && nextGap(thread, size, first, end)) {
            openRun(thread, first, end, false);
            break;
        }
        if ((size_t)(thread->spareEnd - thread->spare) >= (size > settings.minGap ? size : settings.minGap)) {
            first = thread->spare;
            end = thread->spareEnd;
            thread->spare = thread->spareEnd = nullptr;
            thread->since -= end - first; // counted with its block
            openRun(thread, first, end, true);
            break;
        }
        uint32_t block;
        if (!hasEmpty() && takeRecycledBlock(block, false)) {
            thread->gap = blockStart(block);
            thread->blockEnd = thread->gap + BlockSize;
            continue;
        }
        if (!takeFreeBlock(block, mayCollect)) return false;
        first = blockStart(block);
        end = first + BlockSize;
        openRun(thread, first, end, clean[block]);
        clean[block] = 0;
        break;
    }
    // Not before there is a new one: after a failure the runtime does not look at the context, and compiled code goes on with the old limit.
    leaveRun(context);
    context->gc_reserved_2 = first;
    context->alloc_ptr = first + HeaderSize;
    setLimit(context, thread, first, end);
    return true;
}

Object* Heap::allocate(gc_alloc_context* context, size_t size, uint32_t flags, bool mayCollect) {
    if (size <= LargestSmallObject) {
        uint8_t* at = context->alloc_ptr;
        if (at && size <= (size_t)(context->alloc_limit - at)) {
            context->alloc_ptr = at + size;
            return (Object*)at;
        }
    }
    Timed timed(costs.slow);
    if (mayCollect && !settings.keepsMemory && isDue()) return nullptr;
    if (size > LargestSmallObject) {
        Object* object = allocateLarge(size, !(flags & GC_ALLOC_ZEROING_OPTIONAL), mayCollect);
        if (object) context->alloc_bytes_uoh += size;
        return object;
    }
    ThreadHeap* thread = threadHeap(context);
    if (size > settings.largestTiny) {
        if ((size_t)(thread->mediumEnd - thread->mediumStart) < size) {
            if (uint8_t* at = hasEmpty() ? nullptr : gapForMedium(thread, size)) {
                openRun(thread, at, at + size, false);
                context->alloc_bytes += size;
                return (Object*)(at + HeaderSize);
            }
            uint32_t block;
            if (!takeFreeBlock(block, mayCollect)) return nullptr;
            // What is left can be a run for small objects.
            size_t left = thread->mediumEnd - thread->mediumStart;
            if (left > (size_t)(thread->spareEnd - thread->spare)) {
                thread->spare = thread->mediumStart;
                thread->spareEnd = thread->mediumEnd;
            }
            leaveMedium(thread);
            thread->mediumStart = blockStart(block);
            thread->mediumEnd = limitOf(thread->mediumStart + BlockSize);
            openRun(thread, thread->mediumStart, thread->mediumStart + BlockSize, clean[block]);
            thread->total -= BlockSize; // Here, each object is counted by itself.
            clean[block] = 0;
        }
        auto object = (Object*)(thread->mediumStart + HeaderSize);
        thread->mediumStart += size;
        thread->total += size;
        context->alloc_bytes += size;
        return object;
    }
    if (!nextRun(context, thread, size, mayCollect)) return nullptr;
    uint8_t* at = context->alloc_ptr;
    context->alloc_ptr = at + size;
    return (Object*)at;
}

Object* Heap::allocateLarge(size_t size, bool mustBeZero, bool mayCollect) {
    Timed timed(costs.large);
    bool isZero = true;
    LargeObject* object = takeLarge(size, isZero, mayCollect);
    if (!object) return nullptr;
    // Not under the lock. No collection can come in between, since this thread has not reached a safe point.
    if (!isZero) {
        size_t bytes = (size_t)object->pages << PageShift;
        // Of a very large table, only what the program writes to shall take memory.
        if (!mustBeZero) memset(object->start, 0, HeaderSize + 2 * sizeof(void*));
        else if (bytes >= settings.releaseFrom) release(object->start, bytes);
        else memset(object->start, 0, bytes);
    }
    return object->object();
}

LargeObject* Heap::takeLarge(size_t size, bool& isZero, bool mayCollect) {
    size_t pages = (size + PageSize - 1) >> PageShift;
    if (pages > smallSize >> PageShift) return nullptr;
    Locked locked(largeLock);
    // The first place that is large enough, but rather one whose memory the process still has.
    Span* place = nullptr;
    for (size_t i = 0; i < largeFree.count; i++) {
        Span& span = largeFree[i];
        if (span.pages < pages || (place && span.isZero)) continue;
        place = &span;
        if (!span.isZero) break;
    }
    if ((!place || place->isZero) && mayCollect && isDue()) return nullptr;
    uint8_t* at;
    if (place) {
        at = place->start;
        isZero = place->isZero;
        if (!commitLarge(at, pages << PageShift)) return nullptr;
        place->start += pages << PageShift;
        place->pages -= pages; // The sweep drops the empty ones.
    } else {
        if (pages << PageShift > (size_t)(start + heapSize - largeFrontier)) return nullptr;
        at = largeFrontier;
        if (!commitLarge(at, pages << PageShift)) return nullptr;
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
    return &entry;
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
                last.isZero &= span.isZero;
                continue;
            }
        }
        largeFree[kept++] = span;
    }
    if (kept) {
        Span& last = largeFree[kept - 1];
        if (last.isZero && last.start + (last.pages << PageShift) == largeFrontier) {
            largeFrontier = last.start;
            kept--;
        }
    }
    largeFree.count = kept;
}

uint8_t* Heap::previousBit(const uint8_t* p) const {
    size_t offset = (size_t)(p - start), first = blockOf(p) * WordsPerBlock, word = offset >> 9;
    uint64_t bits = bitmap[word].load(std::memory_order_relaxed) & (~(uint64_t)0 >> (63 - ((offset >> 3) & 63)));
    while (!bits) {
        if (word == first) return nullptr;
        bits = bitmap[--word].load(std::memory_order_relaxed);
    }
    return start + (word << 9) + ((size_t)(63 - __builtin_clzll(bits)) << 3);
}

/// If it is the first object of a run, the others follow without gaps, up to where the thread is now. From there on, memory is zero.
/// If it survived the last collection, nothing is behind it that has no bit of its own.
uint8_t* Heap::endOfRun(const uint8_t* found) const {
    uint8_t* first = (uint8_t*)found - HeaderSize;
    return isUsed(first) ? nullptr : nextUsed<true>(first, blockStart(blockOf(first) + 1));
}

/// The object that an address is in, or null. Works between collections, and at the start of one until marks are cleared.
/// The address may be anything: some parts of the stack are searched for what only looks like a reference.
Object* Heap::findObject(const void* address) {
    if (!contains(address)) return nullptr;
    auto p = (uint8_t*)address;
    if (isLarge(p)) {
        if (p >= largeFrontier) return nullptr;
        LargeObject* l = largeAt(p);
        if (!l) return nullptr;
        Object* object = l->object();
        return p >= (uint8_t*)object && object->type && p < l->start + object->space() ? object : nullptr;
    }
    size_t block = blockOf(p);
    if (block >= (NeedsCommit ? blocksInUse() : frontier.load(std::memory_order_relaxed)) || (size_t)(p - start) >= smallSize) return nullptr;
    uint8_t* found = previousBit(p); // No run is longer than a block.
    if (!found) return nullptr;
    uint8_t* end = endOfRun(found);
    while (true) {
        auto object = (Object*)found;
        if (!object->type) return nullptr;
        uint8_t* next = found + object->space();
        if (p < next) return object; // also if it is the end of the object, where the header of the next one is
        if (!end || next + sizeof(void*) > end) return nullptr; // no room for a type
        found = next;
    }
}
