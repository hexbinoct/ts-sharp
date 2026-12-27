#include "collect.h"
#include "locks.h"
#include <sched.h>
#include <sys/resource.h>

Collector collector;

static Lock s_collecting;

static Lock s_finalizersLock;
static List<Object*> s_finalizable; // with a finalizer that has not run
/// Dead, and kept until the finalizer thread has run it. Critical ones (CriticalFinalizerObject) run after all others.
struct FinalizeQueue { List<Object*> objects; size_t at; };
static FinalizeQueue s_finalizeNow[2];

/// The objects for which GC.SuppressFinalize was called. They stay on the lists until they are dead, or until ReRegisterForFinalize. (To search
/// the list each time would take quadratic time, and there is no bit in the object to use.) A hash table, open addressing.
struct ObjectSet {
    static inline Object* const Removed = (Object*)1;
    Object** items;
    size_t capacity, used, count; // used: also those that were removed

    size_t find(Object* object) const {
        size_t i = ((uintptr_t)object >> 3) * 0x9E3779B97F4A7C15 >> 20;
        for (;; i++) {
            Object* here = items[i & (capacity - 1)];
            if (here == object || !here) return i & (capacity - 1);
        }
    }
    bool contains(Object* object) const { return count && items[find(object)] == object; }
    void add(Object* object) {
        if ((used + 1) * 2 > capacity) grow();
        size_t i = find(object);
        if (items[i]) return;
        items[i] = object;
        used++, count++;
    }
    bool remove(Object* object) {
        if (!contains(object)) return false;
        items[find(object)] = Removed;
        count--;
        return true;
    }
    void grow() {
        ObjectSet larger = {};
        larger.capacity = 64;
        while (larger.capacity < count * 4) larger.capacity *= 2;
        larger.items = (Object**)calloc(larger.capacity, sizeof(Object*));
        if (!larger.items) fail("out of memory for the finalizers");
        for (size_t i = 0; i < capacity; i++) {
            if (items[i] && items[i] != Removed) larger.add(items[i]);
        }
        ::free(items);
        *this = larger;
    }
    /// After marking: another object can be at the same address later.
    void forgetDead() {
        if (!used) return;
        ObjectSet alive = {};
        for (size_t i = 0; i < capacity; i++) {
            if (items[i] && items[i] != Removed && heap.isMarked(items[i])) alive.add(items[i]);
        }
        ::free(items);
        *this = alive;
    }
};
static ObjectSet s_suppressed;

struct ProgramObjects { uint8_t* from; uint8_t* to; };
static List<ProgramObjects> s_programRanges;
static List<Object*> s_programObjects; // those with references
static size_t s_programRangesSeen;

static List<Object*> s_roots;

/// Statistics of one collection.
struct Cycle {
    bool isPartial, isGivenUp;
    uint64_t begin, suspended, rootsFound, cleared, marked, weakDone, swept, end;
    size_t allocated, objects, recycledFree, fullFree, recycledBlocks, freeBlocks, usedBlocks, largeBytes, releasedBytes, releasedGaps;
};
static Cycle s_cycle;
static struct { size_t partial; uint64_t suspend, roots, clear, mark, weak, sweep; size_t objects, bytes; uint64_t longest; } s_sum;

// ---------------------------------------------------------------- Finalizers

void Collector::addFinalizable(Object* object) {
    Locked locked(s_finalizersLock);
    // After SuppressFinalize it is still on the list. (New objects are never in the set: a collection removes the dead.)
    if (!s_suppressed.remove(object)) s_finalizable.add(object);
    heap.sinceCollection.fetch_add(64, std::memory_order_relaxed); // the work it makes, as for a handle
}

void Collector::removeFinalizable(Object* object) {
    Locked locked(s_finalizersLock);
    s_suppressed.add(object);
}

Object* Collector::nextToFinalize() {
    Locked locked(s_finalizersLock);
    for (FinalizeQueue& queue : s_finalizeNow) {
        while (queue.at < queue.objects.count) {
            Object* object = queue.objects[queue.at++];
            if (!s_suppressed.remove(object)) return object;
        }
        queue.objects.clear();
        queue.objects.trim();
        queue.at = 0;
    }
    return nullptr;
}

size_t Collector::toFinalize() {
    size_t n = 0;
    for (FinalizeQueue& queue : s_finalizeNow) n += queue.objects.count - queue.at;
    return n;
}

/// Objects that wait for their finalizer are roots, but not after GC.SuppressFinalize.
static void dropSuppressed() {
    if (!s_suppressed.count) return;
    for (FinalizeQueue& queue : s_finalizeNow) {
        size_t kept = queue.at;
        for (size_t i = queue.at; i < queue.objects.count; i++) {
            if (!s_suppressed.remove(queue.objects[i])) queue.objects[kept++] = queue.objects[i];
        }
        queue.objects.count = kept;
    }
}

/// Dead objects with a finalizer live once more. Returns whether there were any.
static bool findDeadFinalizable() {
    size_t kept = 0;
    for (size_t i = 0; i < s_finalizable.count; i++) {
        Object* object = s_finalizable[i];
        if (heap.isMarked(object)) {
            s_finalizable[kept++] = object;
        } else if (!s_suppressed.remove(object) && !runtime->EagerFinalized(object)) {
            s_finalizeNow[object->type->hasCriticalFinalizer()].objects.add(object);
        }
    }
    s_finalizable.count = kept;
    s_finalizable.trim();
    // Those from before were roots, and are marked.
    bool isNew = false;
    for (FinalizeQueue& queue : s_finalizeNow) {
        for (size_t i = queue.at; i < queue.objects.count; i++) {
            if (heap.isMarked(queue.objects[i])) continue;
            markRoot(queue.objects[i]);
            isNew = true;
        }
    }
    return isNew;
}

// ---------------------------------------------------------------- Roots

void Collector::addProgramObjects(uint8_t* from, uint8_t* to) { s_programRanges.add({from, to}); }

static void foundRoot(Object** place, ScanContext*, uint32_t flags) {
    Object* object = *place;
    // Into the middle of an object: a ref to a field, or a word that only looks like one.
    if (flags & GC_CALL_INTERIOR) {
        // It can also be the end of an array, from which a loop counts down. That can be where the next object is, or the end of the heap.
        if (Object* before = heap.findObject((uint8_t*)object - 1)) s_roots.add(before);
        object = heap.findObject(object);
    }
    if (heap.contains(object)) s_roots.add(object);
}

static void findRoots() {
    s_roots.clear();
    ScanContext context;
    context.thread_number = 0;
    context.thread_count = 1;
    context.promotion = true;
    runtime->BeforeGcScanRoots(2, false, false);
    runtime->GcScanRoots(foundRoot, 2, 2, &context);

    for (; s_programRangesSeen < s_programRanges.count; s_programRangesSeen++) {
        ProgramObjects range = s_programRanges[s_programRangesSeen];
        for (uint8_t* at = range.from; at < range.to;) {
            auto object = (Object*)at;
            if (object->type->containsPointers()) s_programObjects.add(object);
            at += object->size();
        }
    }
    for (size_t i = 0; i < s_programObjects.count; i++) {
        Object* object = s_programObjects[i];
        forEachReference(object, object->size(), [](Object** field) {
            if (heap.contains(*field)) s_roots.add(*field);
        });
    }
    for (FinalizeQueue& queue : s_finalizeNow) {
        for (size_t i = queue.at; i < queue.objects.count; i++) s_roots.add(queue.objects[i]);
    }
    handleTable.forEach([](Handle& handle) {
        switch (handle.type) {
        case HNDTYPE_WEAK_SHORT:
        case HNDTYPE_WEAK_LONG:
        case HNDTYPE_WEAK_NATIVE_COM:
        case HNDTYPE_WEAK_INTERIOR_POINTER:
        case HNDTYPE_DEPENDENT:
            return;
        case HNDTYPE_REFCOUNTED:
            if (handle.object && !runtime->RefCountedHandleCallbacks(handle.object)) return;
            break;
        }
        if (heap.contains(handle.object)) s_roots.add(handle.object);
    });
}

/// The second object of a dependent handle lives if the first one does. That can keep the first of another alive, so go on until nothing
/// changes. A chain of them is followed to its end in one pass if the handles have its order, so passes go in both directions in turn.
/// The same for an object and its lock.
static void markDependent() {
    static List<Handle*> waiting; // those whose first object is not marked so far
    waiting.clear();
    if (handleTable.has(HNDTYPE_DEPENDENT)) handleTable.forEach([&](Handle& handle) {
        if (handle.type == HNDTYPE_DEPENDENT && handle.object && handle.extra) waiting.add(&handle);
    });
    bool isNew = true;
    while (isNew) {
        isNew = markLocksOfLiving();
        size_t kept = 0;
        for (size_t i = 0; i < waiting.count; i++) {
            Handle* handle = waiting[i];
            if (!heap.isMarked(handle->object)) {
                waiting[kept++] = handle;
            } else if (!heap.isMarked((Object*)handle->extra)) {
                markRoot((Object*)handle->extra);
                markAll();
                isNew = true;
            }
        }
        waiting.count = kept;
        for (size_t i = 0; i < kept / 2; i++) {
            Handle* other = waiting[i];
            waiting[i] = waiting[kept - 1 - i];
            waiting[kept - 1 - i] = other;
        }
    }
}

static void clearDead(uint32_t type1, uint32_t type2) {
    if (!handleTable.has(type1) && !handleTable.has(type2)) return;
    handleTable.forEach([&](Handle& handle) {
        if ((handle.type != type1 && handle.type != type2) || !handle.object || heap.isMarked(handle.object)) return;
        handle.object = nullptr;
        if (handle.type == HNDTYPE_DEPENDENT) handle.extra = nullptr;
    });
}

// ---------------------------------------------------------------- Tables

/// Blocks are dealt out to the threads in pieces.
static std::atomic<size_t> s_nextPiece;
static constexpr size_t PieceBlocks = 256;

static void clearTables(int, void* blocks) {
    size_t count = (size_t)blocks;
    for (size_t first; (first = s_nextPiece.fetch_add(PieceBlocks, std::memory_order_relaxed)) < count;) {
        size_t n = count - first < PieceBlocks ? count - first : PieceBlocks;
        memset((void*)(heap.bitmap + first * WordsPerBlock), 0, n * WordsPerBlock * sizeof(uint64_t));
        memset((void*)(heap.used + first * UsedWordsPerBlock), 0, n * UsedWordsPerBlock * sizeof(uint64_t));
    }
}

/// Aging. A partial collection keeps what the last one left, and collects the rest. In the language server that is wrong by one edit: each one makes
/// a checker, which survives the collection after the answer, and dies with the next edit. So there an object is old when it was alive after the last
/// two collections. What was alive only after the last one is looked at once more. Hence this keeps the marks of two collections:
/// the bits of both are where a partial collection starts, and the marks of the last one are what counts as the one before next time.
/// The same for the map of used memory, from which the bytes of each block are counted. Cards count for two collections, too (mark.cpp).
struct Aging { size_t blocks; bool isPartial; };

static void ageTables(int, void* argument) {
    auto& aging = *(const Aging*)argument;
    for (size_t first; (first = s_nextPiece.fetch_add(PieceBlocks, std::memory_order_relaxed)) < aging.blocks;) {
        size_t end = aging.blocks - first < PieceBlocks ? aging.blocks : first + PieceBlocks;
        for (size_t block = first; block < end; block++) {
            auto age = [&](std::atomic<uint64_t>* table, std::atomic<uint64_t>* before, size_t words) {
                size_t bits = 0;
                for (size_t w = block * words; w < (block + 1) * words; w++) {
                    uint64_t now = table[w].load(std::memory_order_relaxed), old = before[w].load(std::memory_order_relaxed);
                    if (!(now | old)) continue;
                    before[w].store(now, std::memory_order_relaxed);
                    old = aging.isPartial ? now & old : 0;
                    table[w].store(old, std::memory_order_relaxed);
                    bits += (size_t)__builtin_popcountll(old);
                }
                return bits;
            };
            size_t objects = age(heap.bitmap, heap.bitmapBefore, WordsPerBlock);
            size_t bytes = age(heap.used, heap.usedMapBefore, UsedWordsPerBlock) << UsedShift;
            if (objects) countOld(block, bytes, objects);
            else if (bytes) { // 16 bytes that two dead objects shared, one of either collection
                for (size_t w = block * UsedWordsPerBlock; w < (block + 1) * UsedWordsPerBlock; w++) heap.used[w].store(0, std::memory_order_relaxed);
            }
        }
    }
}

static void age(size_t blocks, bool isPartial) {
    if (mayGiveUp) heap.rememberOwnGaps();
    heap.clearRunBits();
    heap.hasBefore = true;
    Aging aging = {blocks, isPartial};
    s_nextPiece.store(0, std::memory_order_relaxed);
    if (blocks <= PieceBlocks * 4) ageTables(0, &aging);
    else inParallel(ageTables, &aging);
    for (size_t i = 0; i < heap.largeCount; i++) {
        LargeObject& l = heap.large[i];
        uint8_t now = l.marked.load(std::memory_order_relaxed);
        l.marked.store(isPartial && l.start ? now & l.wasMarked : 0, std::memory_order_relaxed);
        l.wasMarked = now;
        if (l.start && l.marked.load(std::memory_order_relaxed)) countOldLarge(l.object()->space());
    }
}

/// A full collection was given up while it marked. The heap was not changed so far, and the tables become what they were. Only the marks of the
/// collection before the last one are lost. In their place, those of the last one count twice: then the next partial collection takes everything
/// for old that has survived one, which is right, too.
static void restoreTables(size_t blocks) {
    forgetWork();
    // liveBytes and what the markers have counted stay wrong. With aging, startMarking clears them at every collection, also at partial ones.
    s_nextPiece.store(0, std::memory_order_relaxed);
    inParallel([](int, void* argument) {
        size_t blocks = (size_t)argument;
        for (size_t first; (first = s_nextPiece.fetch_add(PieceBlocks, std::memory_order_relaxed)) < blocks;) {
            size_t n = blocks - first < PieceBlocks ? blocks - first : PieceBlocks;
            memcpy((void*)(heap.bitmap + first * WordsPerBlock), (void*)(heap.bitmapBefore + first * WordsPerBlock), n * WordsPerBlock * sizeof(uint64_t));
            memcpy((void*)(heap.used + first * UsedWordsPerBlock), (void*)(heap.usedMapBefore + first * UsedWordsPerBlock), n * UsedWordsPerBlock * sizeof(uint64_t));
        }
    }, (void*)blocks);
    for (size_t i = 0; i < heap.largeCount; i++) heap.large[i].marked.store(heap.large[i].wasMarked, std::memory_order_relaxed);
    heap.restoreRuns();
}

enum : uint8_t { Full, Recycled, Empty };
static uint8_t kindOf(size_t live) { return !live ? Empty : BlockSize - live >= settings.minFree ? Recycled : Full; }

static void sweepLarge(size_t mayStay) {
    size_t kept = 0;
    if (!collector.isCompilation) { // What was kept earlier and not used since counts, or a process that lives on would keep more and more.
        for (size_t i = 0; i < heap.largeFree.count; i++) {
            if (!heap.largeFree[i].isZero) kept += heap.largeFree[i].pages << PageShift;
        }
    }
    for (size_t i = 0; i < heap.largeCount; i++) {
        LargeObject& l = heap.large[i];
        if (!l.start || l.marked.load(std::memory_order_relaxed)) continue;
        size_t size = (size_t)l.pages << PageShift;
        memset(heap.pageOwners + ((size_t)(l.start - heap.largeStart()) >> PageShift), 0, l.pages * sizeof(uint32_t));
        // Some can stay: the next hash table or buffer is likely to be as large.
        bool stays = kept + size <= mayStay;
        if (stays) {
            kept += size;
            if (settings.verify) memset(l.start, 0xDB, size);
        } else {
            release(l.start, size);
            s_cycle.releasedBytes += size;
        }
        heap.addLargeFree(l.start, l.pages, !stays);
        heap.largeBytes -= size;
        l.start = nullptr;
        heap.largeUnused.add((uint32_t)i);
    }
    heap.sortLargeFree();
    s_cycle.largeBytes = heap.largeBytes;
}

/// From now on, the write barrier records all references that are stored into the heap. (References to objects of the program, which are
/// outside of these bounds, and null are not interesting.) Before that, it had nothing to do.
#ifdef TSSHARP_NO_BARRIERS
bool switchBarriersOn(uint8_t* cards, uint8_t* bundles, uint8_t* heapStart, uint8_t* used);
#endif
static uint32_t s_cardsSince;
static size_t s_oldToNew;
static uint64_t s_cardsTime;

static void startCards() {
    uint64_t begin = nanoseconds();
    clearCards(heap.frontier.load(std::memory_order_relaxed)); // Copying arrays has set some already.
#ifdef TSSHARP_NO_BARRIERS
    if (!settings.sticky || !switchBarriersOn(heap.cards, heap.bundles, heap.start, (uint8_t*)heap.used)) {
        settings.sticky = settings.aging = false;
        return;
    }
#else
    WriteBarrierParameters barrier = {};
    barrier.operation = WriteBarrierOp::StompEphemeral;
    barrier.is_runtime_suspended = true;
    barrier.ephemeral_low = heap.start;
    barrier.ephemeral_high = heap.start + heap.heapSize;
    runtime->StompWriteBarrier(&barrier);
#endif
    if (collector.ages()) {
        size_t first = (size_t)heap.start;
        heap.bitmapBefore = (std::atomic<uint64_t>*)reserve(heap.smallSize / 64, (size_t)1 << 21);
        heap.usedMapBefore = (std::atomic<uint64_t>*)reserve((heap.smallSize >> UsedShift) / 8, (size_t)1 << 21);
        uint8_t* cards = reserve(heap.heapSize >> CardShift, PageSize);
        uint8_t* bundles = reserve((heap.heapSize >> BundleShift) + PageSize, PageSize);
        if (!heap.bitmapBefore || !heap.usedMapBefore || !cards || !bundles) fail("out of address space");
        heap.cardsBefore = cards - (first >> CardShift);
        heap.bundlesBefore = bundles - (first >> BundleShift);
    }
    heap.usesCards = true;
    s_cardsSince = collector.count.load();
    s_cardsTime = nanoseconds() - begin;
}

/// Whole pages between live objects go back to the system. The gap that they are in does not know: whoever fills it clears it first.
/// Stops when a thread wants to go on.
static void releaseGaps(size_t blocks) {
    for (size_t block = 0; block < blocks && !isWanted.load(std::memory_order_relaxed); block++) {
        if (kindOf(liveBytesOf(block)) == Empty) continue;
        uint8_t* end = heap.blockStart(block + 1);
        for (uint8_t* at = heap.blockStart(block); (at = heap.nextUsed<false>(at, end)) < end;) {
            uint8_t* stop = heap.nextUsed<true>(at, end);
            auto from = (uint8_t*)(((uintptr_t)at + PageSize - 1) & ~(uintptr_t)(PageSize - 1));
            auto to = (uint8_t*)((uintptr_t)stop & ~(uintptr_t)(PageSize - 1));
            if (from < to) {
                release(from, to - from);
                s_cycle.releasedGaps += to - from;
            }
            at = stop;
        }
    }
}

/// Finds the blocks with gaps and the empty ones, and gives memory back that will not be needed before the next collection.
static void sweep(size_t blocks, bool givesBack) {
    size_t spare = givesBack ? 0 : settings.spare; // aging: hardly more is allocated until the next collection, in idle time
    sweepLarge(givesBack || collector.ages() ? spare / 2 : settings.minBudget / 4);

    heap.recycled.clear();
    heap.free.clear();
    heap.nextRecycled.store(0, std::memory_order_relaxed);
    heap.nextFree.store(0, std::memory_order_relaxed);
    heap.searched.clear();
    heap.searchedCount.store(0, std::memory_order_relaxed);
    static List<uint32_t> zero;
    zero.clear();
    size_t last = 0;
    for (size_t block = 0; block < blocks; block++) {
        size_t live = liveBytesOf(block);
        uint8_t kind = kindOf(live);
        if (kind != Empty) last = block + 1;
        if (kind == Recycled) {
            heap.recycled.add((uint32_t)block);
            s_cycle.recycledFree += BlockSize - live;
        } else if (kind == Full) {
            s_cycle.fullFree += BlockSize - live;
        }
    }
    s_cycle.recycledBlocks = heap.recycled.count;

    size_t used = 0; // memory that is not free: what can be allocated until the heap has a certain size is that size minus this
    for (size_t block = 0; block < last; block++) used += kindOf(liveBytesOf(block)) == Full ? BlockSize : liveBytesOf(block);
    used += heap.largeBytes;
    heap.usedBefore = used;
    collector.last.liveBytes = markedBytes();
    if (!s_cycle.isPartial) {
        collector.liveAtFull = markedBytes();
        if (settings.sticky && !heap.usesCards && collector.isCompilation && collector.liveAtFull >= settings.stickyFrom) startCards();
    }
    heap.computeBudget();
    // What the gaps do not cover has to come from empty blocks. Keep that many, with some to spare. A compilation keeps all: it does
    // not get smaller by giving back what it is about to ask for again, and each page costs a fault.
    size_t wanted = givesBack || heap.cardsBefore ? spare >> BlockShift : collector.isCompilation ? last : heap.budget > s_cycle.recycledFree ? (heap.budget - s_cycle.recycledFree) / BlockSize + 16 : 16;
    for (size_t block = 0; block < last; block++) {
        if (kindOf(liveBytesOf(block)) != Empty) continue;
        s_cycle.freeBlocks++;
        if (heap.clean[block]) {
            zero.add((uint32_t)block);
        } else if (heap.free.count < wanted) {
            heap.free.add((uint32_t)block);
        } else {
            size_t end = block + 1;
            while (end < last && kindOf(liveBytesOf(end)) == Empty && !heap.clean[end]) end++;
            release(heap.blockStart(block), (end - block) << BlockShift);
            s_cycle.releasedBytes += (end - block) << BlockShift;
            s_cycle.freeBlocks += end - block - 1;
            for (; block < end; block++) {
                heap.clean[block] = 1;
                zero.add((uint32_t)block);
            }
            block--;
        }
    }
    // Aging: the empty blocks whose memory the process still has come first, unless too much is in gaps already.
    if (heap.cardsBefore) heap.emptyFirst = (double)s_cycle.recycledFree <= (double)collector.last.liveBytes * settings.mostGaps ? heap.free.count : 0;
    for (size_t i = 0; i < zero.count; i++) heap.free.add(zero[i]);
    // Empty blocks at the end become new ones again.
    if (last < blocks && collector.isCompilation) {
        for (size_t block = last; block < blocks; block++) heap.free.add((uint32_t)block);
    } else if (last < blocks) {
        size_t first = last;
        while (first < blocks && heap.clean[first]) first++;
        if (first < blocks) {
            release(heap.blockStart(first), (blocks - first) << BlockShift);
            s_cycle.releasedBytes += (blocks - first) << BlockShift;
        }
        heap.frontier.store(last, std::memory_order_relaxed);
    }
    s_cycle.usedBlocks = last - s_cycle.freeBlocks;
    if (givesBack) {
        releaseGaps(last);
        freeChunks();
        if (heap.hasBefore) { // The next collection looks at everything, and makes them again.
            heap.hasBefore = false;
            release((void*)heap.bitmapBefore, (blocks * WordsPerBlock * sizeof(uint64_t) + PageSize - 1) & ~(PageSize - 1));
            release((void*)heap.usedMapBefore, (blocks * UsedWordsPerBlock * sizeof(uint64_t) + PageSize - 1) & ~(PageSize - 1));
        }
    }
}

// ---------------------------------------------------------------- Verification

static void complain(const char* what, Object* object, Object** field) {
    fprintf(stderr, "GC %u: %s: object %p, type %p, field %p -> %p\n", collector.count.load(), what, (void*)object,
        object ? (void*)object->type : nullptr, (void*)field, field ? (void*)*field : nullptr);
    abort();
}

static void checkReferences(Object* object, bool isAfter) {
    MethodTable* type = object->type;
    if (!type || ((uintptr_t)type & 7) || heap.contains(type)) complain("not an object", object, nullptr);
    if (!type->containsPointers()) return;
    forEachReference(object, object->size(), [=](Object** field) {
        Object* target = *field;
        if (!target || !heap.contains(target)) return;
        if (isAfter && !heap.isMarked(target)) complain("reference to a dead object", object, field);
        if (heap.isLarge(target)) {
            LargeObject* l = heap.largeAt(target);
            if (!l || l->object() != target) complain("reference to no large object", object, field);
        } else if (heap.findObject(target) != target) {
            complain("reference to no object", object, field);
        }
    });
}

/// All objects that can be found: the live ones of last time (whose memory could only have been changed by mistake), and all of the
/// runs since then. Dead ones are checked, too: what they refer to was alive when the run began.
static size_t checkHeap(size_t blocks, bool isAfter) {
    struct Work { std::atomic<size_t> next, objects; size_t blocks; bool isAfter; } work = {{0}, {0}, blocks, isAfter};
    inParallel([](int, void* argument) {
        auto& work = *(Work*)argument;
        size_t objects = 0;
        for (size_t block; (block = work.next.fetch_add(1, std::memory_order_relaxed)) < work.blocks;) {
            for (size_t w = block * WordsPerBlock; w < (block + 1) * WordsPerBlock; w++) {
                for (uint64_t bits = heap.bitmap[w].load(std::memory_order_relaxed); bits; bits &= bits - 1) {
                    uint8_t* at = heap.start + (w << 9) + ((size_t)__builtin_ctzll(bits) << 3);
                    uint8_t* end = heap.endOfRun(at);
                    while (((Object*)at)->type) {
                        auto object = (Object*)at;
                        checkReferences(object, work.isAfter);
                        objects++;
                        at += object->space();
                        if (at - HeaderSize > heap.blockStart(block + 1)) complain("object longer than its block", object, nullptr);
                        if (work.isAfter || !end || at + sizeof(void*) > end) break; // Afterwards, everything alive has a bit.
                    }
                }
            }
        }
        work.objects.fetch_add(objects, std::memory_order_relaxed);
    }, &work);
    size_t objects = work.objects.load();
    for (size_t i = 0; i < heap.largeCount; i++) {
        LargeObject& l = heap.large[i];
        if (!l.start || (isAfter && !l.marked.load(std::memory_order_relaxed))) continue;
        checkReferences(l.object(), isAfter);
        objects++;
    }
    return objects;
}

/// Before a partial collection marks: where an old object refers to a new one, there must be a card, or else the new one is only found if
/// something else refers to it, too. This does not wait for that: it finds every store without a barrier at the next collection.
static size_t checkCards(size_t blocks) {
    size_t found = 0;
    auto check = [&](Object* object) {
        if (!object->type->containsPointers()) return;
        forEachReference(object, object->size(), [&](Object** field) {
            if (!*field || !heap.contains(*field) || heap.isMarked(*field)) return;
            found++;
            if (!heap.cards[(uintptr_t)field >> CardShift] && !(heap.cardsBefore && heap.cardsBefore[(uintptr_t)field >> CardShift])) complain("no card for the reference of an old object to a new one", object, field);
            if (!heap.bundles[(uintptr_t)field >> BundleShift] && !(heap.cardsBefore && heap.bundlesBefore[(uintptr_t)field >> BundleShift])) complain("no bundle for the reference of an old object to a new one", object, field);
        });
    };
    for (size_t w = 0; w < blocks * WordsPerBlock; w++) {
        for (uint64_t bits = heap.bitmap[w].load(std::memory_order_relaxed); bits; bits &= bits - 1) {
            check((Object*)(heap.start + (w << 9) + ((size_t)__builtin_ctzll(bits) << 3)));
        }
    }
    for (size_t i = 0; i < heap.largeCount; i++) {
        if (heap.large[i].start && heap.large[i].marked.load(std::memory_order_relaxed)) check(heap.large[i].object());
    }
    return found;
}

/// So that whoever still uses a dead object fails soon.
static void poisonFree(size_t blocks) {
    for (size_t block = 0; block < blocks; block++) {
        if (heap.clean[block]) continue;
        uint8_t* end = heap.blockStart(block + 1);
        for (uint8_t* at = heap.blockStart(block); at < end;) {
            uint8_t* live = heap.nextBit(at, end);
            uint8_t* stop = live ? live - HeaderSize : end;
            memset(at, 0xDB, stop - at);
            at = live ? stop + ((Object*)live)->space() : end;
        }
    }
}

// ---------------------------------------------------------------- The collection

static double ms(uint64_t from, uint64_t to) { return (double)(to - from) / 1e6; }
static double mb(size_t bytes) { return (double)bytes / (1 << 20); }

/// How many processors the program was using since the last call, collections not counted.
static double coresUsed(const Cycle& c) {
    static uint64_t s_cpu, s_time;
    static uint64_t s_cpuAtBegin;
    auto cpu = [] {
        timespec t;
        clock_gettime(CLOCK_PROCESS_CPUTIME_ID, &t);
        return (uint64_t)t.tv_sec * 1000000000 + t.tv_nsec;
    };
    if (c.end == 0) { // at the beginning of a collection
        s_cpuAtBegin = cpu();
        return 0;
    }
    double cores = (double)(s_cpuAtBegin - s_cpu) / (double)(c.begin - (s_time ? s_time : collector.startOfProcess));
    s_cpu = cpu();
    s_time = c.end;
    return cores;
}

static void report() {
    const Cycle& c = s_cycle;
    fprintf(stderr,
        "GC %u%s: %.1f ms (stop %.2f, roots %.2f, clear %.2f, mark %.2f, weak %.2f, sweep %.2f), allocated %.1f MB, alive %.1f MB in %zu objects, "
        "%.1f MB large; blocks: %zu used, %zu of them with gaps of %.1f MB, %zu empty; %.1f MB lost in blocks that are nearly full; "
        "released %.1f MB and %.1f MB in gaps, next after %.1f MB; at %.0f ms, %.1f cores in use before; cards of %.1f MB\n",
        collector.count.load(), c.isGivenUp ? " (given up)" : c.isPartial ? " (new objects)" : "", ms(c.begin, c.end), ms(c.begin, c.suspended), ms(c.suspended, c.rootsFound), ms(c.rootsFound, c.cleared),
        ms(c.cleared, c.marked), ms(c.marked, c.weakDone), ms(c.weakDone, c.swept), mb(c.allocated), mb(collector.last.liveBytes), c.objects,
        mb(c.largeBytes), c.usedBlocks, c.recycledBlocks, mb(c.recycledFree), c.freeBlocks, mb(c.fullFree), mb(c.releasedBytes), mb(c.releasedGaps), mb(heap.budget),
        ms(collector.startOfProcess, c.begin), coresUsed(c), c.isPartial ? mb(cardsSeen() << CardShift) : 0);
}

static void forgetRun(gc_alloc_context* context, void*) {
    heap.leaveRun(context);
    if (auto thread = (ThreadHeap*)context->gc_reserved_1) {
        heap.leaveMedium(thread);
        thread->reset();
    }
}

static void flushCache(int, void* blocks) {
    size_t count = (size_t)blocks;
    for (size_t first; (first = s_nextPiece.fetch_add(PieceBlocks, std::memory_order_relaxed)) < count;) {
        size_t end = first + PieceBlocks < count ? first + PieceBlocks : count;
        for (uint8_t* p = heap.blockStart(first); p < heap.blockStart(end); p += 64) __builtin_ia32_clflush(p);
        for (size_t w = first * WordsPerBlock; w < end * WordsPerBlock; w += 8) __builtin_ia32_clflush(&heap.bitmap[w]);
    }
    __builtin_ia32_mfence();
}

/// To measure changes of the marking: does it again and again on the same heap, and prints the best and the median time.
static void repeatMarking(size_t blocks) {
    static uint64_t times[1000];
    int n = settings.repeat > 1000 ? 1000 : settings.repeat;
    for (int i = 0; i < n; i++) {
        startMarking(blocks);
        s_nextPiece.store(0, std::memory_order_relaxed);
        inParallel(clearTables, (void*)blocks);
        for (size_t l = 0; l < heap.largeCount; l++) heap.large[l].marked.store(0, std::memory_order_relaxed);
        // As it would be after the program has run for a while: not in the cache.
        s_nextPiece.store(0, std::memory_order_relaxed);
        inParallel(flushCache, (void*)blocks);
        uint64_t begin = nanoseconds();
        for (size_t r = 0; r < s_roots.count; r++) markRoot(s_roots[r]);
        markAll();
        times[i] = nanoseconds() - begin;
    }
    qsort(times, n, sizeof(times[0]), [](const void* a, const void* b) { return *(const uint64_t*)a < *(const uint64_t*)b ? -1 : 1; });
    double bytes = (double)markedBytes() / (1 << 20);
    fprintf(stderr, "GC %u: marking %.1f MB, %zu objects with %d threads, %d times: best %.2f ms, median %.2f ms, %.2f GB/s\n", collector.count.load(), bytes,
        markedObjects(), markingThreads(), n, (double)times[0] / 1e6, (double)times[n / 2] / 1e6, bytes / 1024 / ((double)times[0] / 1e9));
}

/// Whether to look only at what is new. Then everything that was alive at the last collection counts as alive.
static bool choosePartial(Collector::Reason reason) {
    // While types are checked, old objects hardly ever die (docs/GC.md 4.4). When a project ends, nearly all do: that is a forced
    // collection. While files are written, 3 to 5 % do each time.
    if (!heap.usesCards || (heap.cardsBefore && !heap.hasBefore) || reason == Collector::Everything || reason == Collector::GiveBack) return false;
    return reason == Collector::NewObjects || (double)collector.last.liveBytes < (double)collector.liveAtFull * settings.fullGrowth;
}

static void collectStopped(Collector::Reason reason, bool isIdle) {
    Cycle& c = s_cycle;
    // Before the first collection of a server, so that this one can already be given up. Not at the start of the process: it takes 8 ms.
    static bool isFirst = false;
    if (collector.ages() && !heap.usesCards) {
        startCards();
        isFirst = heap.usesCards;
    }
    c.isPartial = choosePartial(reason);
    mayGiveUp = isIdle && !c.isPartial && heap.cardsBefore;
    size_t blocks = heap.frontier.load(std::memory_order_relaxed);
    if (blocks > heap.smallSize >> BlockShift) blocks = heap.smallSize >> BlockShift;
    runtime->GcStartWork(2, 2);
    // The rest of each run is empty and zero, which is how findObject knows where it ends.
    runtime->GcEnumAllocContexts(forgetRun, nullptr);
    size_t before = settings.verify ? checkHeap(blocks, false) : 0;
    heap.collectCounts();
    dropSuppressed();
    findRoots();
    c.rootsFound = nanoseconds();

    if (settings.hugeTables && blocks >= 2048) { // 64 MB: then the bitmap has 1 MB
        auto advise = [](void* table, size_t bytes) { madvise(table, (bytes + 0x1fffff) & ~(size_t)0x1fffff, MADV_HUGEPAGE); };
        advise((void*)heap.bitmap, blocks * WordsPerBlock * sizeof(uint64_t));
        advise((void*)heap.used, blocks * UsedWordsPerBlock * sizeof(uint64_t));
    }
    bool ages = heap.cardsBefore;
    startMarking(blocks, c.isPartial && !ages); // restoreTables relies on it that aging always begins with zeros.
    if (ages) {
        age(blocks, c.isPartial);
        if (c.isPartial && settings.checkCards) s_oldToNew += checkCards(blocks);
    } else if (c.isPartial) {
        heap.clearRunBits();
        if (settings.checkCards) s_oldToNew += checkCards(blocks);
    } else {
        s_nextPiece.store(0, std::memory_order_relaxed);
        if (blocks <= PieceBlocks * 4) clearTables(0, (void*)blocks); // less work than waking the others
        else inParallel(clearTables, (void*)blocks);
        for (size_t i = 0; i < heap.largeCount; i++) heap.large[i].marked.store(0, std::memory_order_relaxed);
        if (heap.usesCards) clearCards(blocks); // Everything that survives is old. What will be new does not exist yet.
    }
    if (!ages) heap.forgetRuns();
    c.cleared = nanoseconds();

    for (size_t i = 0; i < s_roots.count; i++) markRoot(s_roots[i]);
    if (c.isPartial) markFromCards(blocks);
    else markAll();
    c.marked = nanoseconds();
    if (mayGiveUp && isWanted.load()) {
        restoreTables(blocks);
        if (isFirst) heap.hasBefore = false; // see below
        if (settings.verify) checkHeap(blocks, false);
        c.isGivenUp = true;
        c.weakDone = c.swept = nanoseconds();
        runtime->GcDone(2);
        return;
    }
    mayGiveUp = false;
    if (ages) {
        heap.forgetRuns();
        if (!c.isPartial) clearCards(blocks);
        // Runs were not written down before the barriers were on, so the first object of each still had its bit, and age has taken that for a mark. No partial
        // collection may build on this: stores into these objects have left no cards.
        if (isFirst) isFirst = heap.hasBefore = false;
    }
    if (settings.repeat && !c.isPartial) repeatMarking(blocks);

    ScanContext context;
    context.promotion = true;
    runtime->AfterGcScanRoots(2, 2, &context);
    markDependent();
    clearDead(HNDTYPE_WEAK_SHORT, HNDTYPE_WEAK_INTERIOR_POINTER);
    if (findDeadFinalizable()) {
        markAll();
        markDependent();
    }
    clearDead(HNDTYPE_WEAK_LONG, HNDTYPE_DEPENDENT);
    clearDead(HNDTYPE_REFCOUNTED, HNDTYPE_WEAK_NATIVE_COM);
    s_suppressed.forgetDead();
    removeLocksOfDead();
    handleTable.trim();
    c.weakDone = nanoseconds();

    if (settings.verify || (settings.checkCards && c.isPartial)) {
        size_t after = checkHeap(blocks, true);
        if (after != markedObjects()) complain("a different number of objects was marked than found", nullptr, nullptr);
        if (settings.verify > 1) fprintf(stderr, "GC %u: %zu objects before, %zu after\n", collector.count.load(), before, after);
    }
    sweep(blocks, reason == Collector::GiveBack);
    if (settings.verify) poisonFree(heap.frontier.load(std::memory_order_relaxed));
    c.swept = nanoseconds();
    c.objects = markedObjects();
    c.allocated = heap.sinceCollection.exchange(0, std::memory_order_relaxed);
    runtime->GcDone(2);
}

bool Collector::isWorthIt() const {
    size_t isNew = heap.sinceCollection.load(std::memory_order_relaxed);
    return isNew >= settings.minGarbage || isNew + last.liveBytes >= liveAtEnd + 2 * settings.minGarbage;
}

void Collector::becomeServer() {
    if (isCompilation || heap.isLimited || setting("TSGC_AGING", 1) == 0) return;
    settings.aging = true;
    settings.fullGrowth = setting("TSGC_FULL_GROWTH", 3);
    settings.partialGrowth = setting("TSGC_PARTIAL_GROWTH", 1);
    settings.minPartialBudget = (size_t)(setting("TSGC_PARTIAL_BUDGET_MB", 384) * (1 << 20));
}

void Collector::collect(Reason reason, bool isIdle) {
    uint32_t seen = count.load(std::memory_order_acquire);
    // A thread that waits here must not keep the others from stopping.
    bool wasCooperative = runtime->EnablePreemptiveGC();
    s_collecting.enter();
    if (reason != Budget || (count.load(std::memory_order_relaxed) == seen && heap.isDue())) {
        s_cycle = {};
        const Cycle& c = s_cycle;
        static int s_attempts; // to give memory back, one after the other, that were given up
        if (reason == GiveBack && s_attempts == 4) isIdle = false;
        s_cycle.begin = nanoseconds();
        if (settings.stats > 1) coresUsed(c);
        isWanted.store(false, std::memory_order_relaxed);
        runtime->SuspendEE(SUSPEND_FOR_GC);
        s_cycle.suspended = nanoseconds();
        isRunning.store(true, std::memory_order_release);
        count.fetch_add(1, std::memory_order_acq_rel);
        collectStopped(reason, isIdle);
        mayGiveUp = false;
        if (c.isGivenUp) givenUp++;
        if (reason == GiveBack) s_attempts = c.isGivenUp ? s_attempts + 1 : 0;
        if (c.isPartial) s_sum.partial++;
        if (!c.isGivenUp) {
            last.freeBytes = c.recycledFree;
            last.heapBytes = c.usedBlocks * BlockSize + c.largeBytes;
        }
        last.finalizable = toFinalize();
        last.started = c.begin;
        bool hasFinalizers = toFinalize() != 0;
        isRunning.store(false, std::memory_order_release);
        runtime->RestartEE(true);
        s_cycle.end = nanoseconds();
        last.pause = s_cycle.end - s_cycle.begin;
        totalPause += last.pause;
        s_sum.suspend += c.suspended - c.begin;
        s_sum.roots += c.rootsFound - c.suspended;
        s_sum.clear += c.cleared - c.rootsFound;
        s_sum.mark += c.marked - c.cleared;
        s_sum.weak += c.weakDone - c.marked;
        s_sum.sweep += c.swept - c.weakDone;
        s_sum.objects += c.objects;
        s_sum.bytes += last.liveBytes;
        if (last.pause > s_sum.longest) s_sum.longest = last.pause;
        if (settings.stats > 1) report();
        if (hasFinalizers) runtime->EnableFinalization(true);
    }
    s_collecting.leave();
    if (wasCooperative) runtime->DisablePreemptiveGC();
}

static const uint64_t s_firstTick = __builtin_ia32_rdtsc();

void Collector::printTotals() {
    fprintf(stderr,
        "GC: %u collections, %zu of them partial, %.1f ms (stop %.1f, roots %.1f, clear %.1f, mark %.1f, weak %.1f, sweep %.1f), longest %.1f ms; marked %.1f MB in %zu "
        "objects; allocated %.1f MB; %zu blocks ever used, %.1f MB large\n",
        count.load(), s_sum.partial, (double)totalPause / 1e6, (double)s_sum.suspend / 1e6, (double)s_sum.roots / 1e6, (double)s_sum.clear / 1e6,
        (double)s_sum.mark / 1e6, (double)s_sum.weak / 1e6, (double)s_sum.sweep / 1e6, (double)s_sum.longest / 1e6, mb(s_sum.bytes),
        s_sum.objects, mb(heap.totalAllocated()), heap.frontier.load(), mb(heap.largeBytes));
    if (settings.checkCards && heap.usesCards) fprintf(stderr, "GC: %zu references from old objects to new ones had their cards\n", s_oldToNew);
    if (heap.usesCards) fprintf(stderr, "GC: write barriers were switched on by collection %u, in %.1f ms\n", s_cardsSince, (double)s_cardsTime / 1e6);
    fprintf(stderr, "GC: %s; hints %s, %u projects have ended; the next collection is due after %.0f MB, %.1f MB have been allocated\n",
        isCompilation ? "a compilation" : "not a compilation", !settings.hints ? "are ignored" : wasAsked ? "are used" : "WERE NOT GIVEN (only -b does)", endHints, mb(heap.budget),
        mb(heap.sinceCollection.load()));
    // The clock's frequency, measured over the life of the process.
    double ticksPerMs = (double)(__builtin_ia32_rdtsc() - s_firstTick) / ((double)(nanoseconds() - startOfProcess) / 1e6);
    auto time = [=](std::atomic<uint64_t>& ticks) { return (double)ticks.load() / ticksPerMs; };
    rusage use;
    getrusage(RUSAGE_SELF, &use);
    fprintf(stderr,
        "GC: allocation outside of collections: %.1f ms of CPU (walking blocks %.1f, clearing %.1f, large objects %.1f), %zu runs, %.1f MB cleared; "
        "process: %.2f s user, %.2f s system, %ld page faults, %ld MB at most\n",
        time(costs.slow), time(costs.walking), time(costs.clearing), time(costs.large), (size_t)costs.runs.load(), mb(costs.cleared.load()),
        (double)use.ru_utime.tv_sec + (double)use.ru_utime.tv_usec / 1e6, (double)use.ru_stime.tv_sec + (double)use.ru_stime.tv_usec / 1e6,
        use.ru_minflt, use.ru_maxrss / 1024);
}
