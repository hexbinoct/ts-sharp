#include "collect.h"
#include <sched.h>

Collector collector;

static Lock s_collecting;

static Lock s_finalizersLock;
static List<Object*> s_finalizable; // with a finalizer that has not run
static List<Object*> s_finalizeNow; // dead, and kept until the finalizer thread has run it
static size_t s_finalizeAt;

struct ProgramObjects { uint8_t* from; uint8_t* to; };
static List<ProgramObjects> s_programRanges;
static List<Object*> s_programObjects; // those with references
static size_t s_programRangesSeen;

static List<Object*> s_roots;

/// Statistics of one collection.
struct Cycle {
    uint64_t begin, suspended, rootsFound, cleared, marked, weakDone, swept, end;
    size_t allocated, objects, holes, holeBytes, lineBytes, recycledBlocks, freeBlocks, usedBlocks, largeBytes, releasedBytes;
};
static Cycle s_cycle;
static struct { uint64_t suspend, roots, clear, mark, weak, sweep; size_t objects, bytes; uint64_t longest; } s_sum;

// ---------------------------------------------------------------- Finalizers

void Collector::addFinalizable(Object* object) {
    Locked locked(s_finalizersLock);
    s_finalizable.add(object);
}

Object* Collector::nextToFinalize() {
    Locked locked(s_finalizersLock);
    while (s_finalizeAt < s_finalizeNow.count) {
        Object* object = s_finalizeNow[s_finalizeAt++];
        if (object->header() & Object::FinalizerHasRun) { // GC.SuppressFinalize came just in time
            object->header() &= ~Object::FinalizerHasRun;
            continue;
        }
        return object;
    }
    s_finalizeNow.clear();
    s_finalizeAt = 0;
    return nullptr;
}

size_t Collector::toFinalize() { return s_finalizeNow.count - s_finalizeAt; }

/// Dead objects with a finalizer live once more. Returns whether there were any.
static bool findDeadFinalizable() {
    size_t kept = 0, before = s_finalizeNow.count;
    for (size_t i = 0; i < s_finalizable.count; i++) {
        Object* object = s_finalizable[i];
        if (heap.isMarked(object)) {
            s_finalizable[kept++] = object;
        } else if (object->header() & Object::FinalizerHasRun) {
            object->header() &= ~Object::FinalizerHasRun; // Suppressed. It would have to be registered again.
        } else if (!runtime->EagerFinalized(object)) {
            s_finalizeNow.add(object);
        }
    }
    s_finalizable.count = kept;
    for (size_t i = before; i < s_finalizeNow.count; i++) markRoot(s_finalizeNow[i]);
    return s_finalizeNow.count > before;
}

// ---------------------------------------------------------------- Roots

void Collector::addProgramObjects(uint8_t* from, uint8_t* to) { s_programRanges.add({from, to}); }

static void foundRoot(Object** place, ScanContext*, uint32_t flags) {
    Object* object = *place;
    if (!heap.contains(object)) return;
    // Into the middle of an object: a ref to a field, or a word that only looks like one.
    if (flags & GC_CALL_INTERIOR) object = heap.findObject(object);
    if (object) s_roots.add(object);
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
    for (size_t i = s_finalizeAt; i < s_finalizeNow.count; i++) s_roots.add(s_finalizeNow[i]);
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

/// The second object of a dependent handle lives if the first one does. One can keep the first of another alive.
static void markDependent() {
    bool isNew;
    do {
        isNew = false;
        handleTable.forEach([&](Handle& handle) {
            if (handle.type != HNDTYPE_DEPENDENT || !handle.object || !heap.isMarked(handle.object)) return;
            auto second = (Object*)handle.extra;
            if (heap.isMarked(second)) return;
            markRoot(second);
            isNew = true;
        });
        if (isNew) markAll();
    } while (isNew);
}

static void clearDead(uint32_t type1, uint32_t type2) {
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
        memset(heap.lines + first * LinesPerBlock, 0, n * LinesPerBlock);
    }
}

struct BlockUse { uint8_t kind; uint16_t freeLines, holes, liveLines; }; // of holes that are large enough
enum : uint8_t { Full, Recycled, Empty };
static List<BlockUse> s_uses;

static void lookAtBlocks(int, void* blocks) {
    size_t count = (size_t)blocks;
    uint32_t minLines = (uint32_t)((settings.minHole + LineSize - 1) >> LineShift);
    for (size_t first; (first = s_nextPiece.fetch_add(PieceBlocks, std::memory_order_relaxed)) < count;) {
        size_t end = first + PieceBlocks < count ? first + PieceBlocks : count;
        for (size_t block = first; block < end; block++) {
            const uint8_t* lines = heap.lines + block * LinesPerBlock;
            BlockUse use = {Full, 0, 0, 0};
            uint32_t run = 0;
            // Eight lines at a time: most groups are all free or all used.
            for (size_t i = 0; i < LinesPerBlock; i += 8) {
                uint64_t eight = *(const uint64_t*)(lines + i);
                if (!eight) {
                    run += 8;
                    continue;
                }
                for (size_t j = i; j < i + 8; j++) {
                    if (!lines[j]) {
                        run++;
                        continue;
                    }
                    use.liveLines++;
                    if (run >= minLines) {
                        use.freeLines += run;
                        use.holes++;
                    }
                    run = 0;
                }
            }
            if (run == LinesPerBlock) use.kind = Empty;
            else {
                if (run >= minLines) {
                    use.freeLines += run;
                    use.holes++;
                }
                if (use.holes) use.kind = Recycled;
            }
            s_uses[block] = use;
        }
    }
}

static void sweepLarge() {
    for (size_t i = 0; i < heap.largeCount; i++) {
        LargeObject& l = heap.large[i];
        if (!l.start || l.marked.load(std::memory_order_relaxed)) continue;
        size_t size = (size_t)l.pages << PageShift;
        memset(heap.pageOwners + ((size_t)(l.start - heap.largeStart()) >> PageShift), 0, l.pages * sizeof(uint32_t));
        heap.addLargeFree(l.start, l.pages);
        release(l.start, size);
        s_cycle.releasedBytes += size;
        heap.largeBytes -= size;
        l.start = nullptr;
        heap.largeUnused.add((uint32_t)i);
    }
    heap.sortLargeFree();
    s_cycle.largeBytes = heap.largeBytes;
}

/// Finds the holes and the empty blocks, and gives memory back that will not be needed before the next collection.
static void sweep(size_t blocks) {
    s_uses.clear();
    if (s_uses.capacity < blocks) s_uses.grow(blocks);
    s_uses.count = blocks;
    s_nextPiece.store(0, std::memory_order_relaxed);
    inParallel(lookAtBlocks, (void*)blocks);
    sweepLarge();

    heap.recycled.clear();
    heap.free.clear();
    heap.nextRecycled.store(0, std::memory_order_relaxed);
    heap.nextFree.store(0, std::memory_order_relaxed);
    static List<uint32_t> zero;
    zero.clear();
    size_t last = 0;
    for (size_t block = 0; block < blocks; block++) {
        BlockUse use = s_uses[block];
        if (use.kind != Empty) last = block + 1;
        s_cycle.lineBytes += use.liveLines * LineSize;
        if (use.kind == Recycled) {
            heap.recycled.add((uint32_t)block);
            s_cycle.holes += use.holes;
            s_cycle.holeBytes += use.freeLines * LineSize;
        }
    }
    s_cycle.recycledBlocks = heap.recycled.count;

    heap.budget = (size_t)((double)(markedBytes()) * settings.growth);
    if (heap.budget < settings.minBudget) heap.budget = settings.minBudget;
    // What the holes do not cover has to come from empty blocks. Keep that many, with some to spare.
    size_t wanted = heap.budget > s_cycle.holeBytes ? (heap.budget - s_cycle.holeBytes) / BlockSize + 16 : 16;
    for (size_t block = 0; block < last; block++) {
        if (s_uses[block].kind != Empty) continue;
        s_cycle.freeBlocks++;
        if (heap.clean[block]) {
            zero.add((uint32_t)block);
        } else if (heap.free.count < wanted) {
            heap.free.add((uint32_t)block);
        } else {
            size_t end = block + 1;
            while (end < last && s_uses[end].kind == Empty && !heap.clean[end]) end++;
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
    for (size_t i = 0; i < zero.count; i++) heap.free.add(zero[i]);
    // Empty blocks at the end become new ones again.
    if (last < blocks) {
        size_t first = last;
        while (first < blocks && heap.clean[first]) first++;
        if (first < blocks) {
            release(heap.blockStart(first), (blocks - first) << BlockShift);
            s_cycle.releasedBytes += (blocks - first) << BlockShift;
        }
        heap.frontier.store(last, std::memory_order_relaxed);
    }
    s_cycle.usedBlocks = last - s_cycle.freeBlocks;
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
    size_t objects = 0;
    for (size_t block = 0; block < blocks; block++) {
        for (size_t w = block * WordsPerBlock; w < (block + 1) * WordsPerBlock; w++) {
            for (uint64_t bits = heap.bitmap[w].load(std::memory_order_relaxed); bits; bits &= bits - 1) {
                uint8_t* at = heap.start + (w << 9) + ((size_t)__builtin_ctzll(bits) << 3);
                bool isRun = heap.lines[(at - HeaderSize - heap.start) >> LineShift] == Fresh;
                uint8_t* end = heap.blockStart(block + 1);
                while (at < end && ((Object*)at)->type) {
                    auto object = (Object*)at;
                    checkReferences(object, isAfter);
                    objects++;
                    at += object->size();
                    if (at - HeaderSize > end) complain("object longer than its block", object, nullptr);
                    if (!isRun || at >= end || heap.lines[(at - heap.start) >> LineShift] != Fresh) break;
                }
            }
        }
    }
    for (size_t i = 0; i < heap.largeCount; i++) {
        LargeObject& l = heap.large[i];
        if (!l.start || (isAfter && !l.marked.load(std::memory_order_relaxed))) continue;
        checkReferences(l.object(), isAfter);
        objects++;
    }
    return objects;
}

/// So that whoever still uses a dead object fails soon.
static void poisonFree(size_t blocks) {
    for (size_t line = 0; line < blocks * LinesPerBlock; line++) {
        if (heap.lines[line] == Free && !heap.clean[line / LinesPerBlock]) memset(heap.start + line * LineSize, 0xDB, LineSize);
    }
}

// ---------------------------------------------------------------- The collection

static double ms(uint64_t from, uint64_t to) { return (double)(to - from) / 1e6; }
static double mb(size_t bytes) { return (double)bytes / (1 << 20); }

static void report() {
    const Cycle& c = s_cycle;
    fprintf(stderr,
        "GC %u: %.1f ms (stop %.2f, roots %.2f, clear %.2f, mark %.2f, weak %.2f, sweep %.2f), allocated %.1f MB, alive %.1f MB in %zu objects, "
        "%.1f MB large; blocks: %zu used, %zu with %zu holes of %.1f MB, %zu empty; free but lost: %.1f MB on used lines, %.1f MB in small holes; "
        "released %.1f MB, next after %.1f MB\n",
        collector.count.load(), ms(c.begin, c.end), ms(c.begin, c.suspended), ms(c.suspended, c.rootsFound), ms(c.rootsFound, c.cleared),
        ms(c.cleared, c.marked), ms(c.marked, c.weakDone), ms(c.weakDone, c.swept), mb(c.allocated), mb(collector.last.liveBytes), c.objects,
        mb(c.largeBytes), c.usedBlocks, c.recycledBlocks, c.holes, mb(c.holeBytes), c.freeBlocks, mb(c.lineBytes - markedSmallBytes()),
        mb(c.usedBlocks * BlockSize - c.lineBytes - c.holeBytes), mb(c.releasedBytes), mb(heap.budget));
}

static void forgetRun(gc_alloc_context* context, void*) {
    heap.leaveRun(context);
    if (context->gc_reserved_1) ((ThreadHeap*)context->gc_reserved_1)->reset();
}

/// To measure changes of the marking: does it again and again on the same heap, and prints the best and the median time.
static void repeatMarking(size_t blocks) {
    static uint64_t times[1000];
    int n = settings.repeat > 1000 ? 1000 : settings.repeat;
    for (int i = 0; i < n; i++) {
        startMarking();
        s_nextPiece.store(0, std::memory_order_relaxed);
        inParallel(clearTables, (void*)blocks);
        for (size_t l = 0; l < heap.largeCount; l++) heap.large[l].marked.store(0, std::memory_order_relaxed);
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

static void collectStopped() {
    Cycle& c = s_cycle;
    size_t blocks = heap.frontier.load(std::memory_order_relaxed);
    if (blocks > SmallSpaceSize >> BlockShift) blocks = SmallSpaceSize >> BlockShift;
    runtime->GcStartWork(2, 2);
    // The rest of each run is empty and zero, which is how findObject knows where it ends.
    runtime->GcEnumAllocContexts(forgetRun, nullptr);
    size_t before = settings.verify ? checkHeap(blocks, false) : 0;
    findRoots();
    c.rootsFound = nanoseconds();

    startMarking();
    s_nextPiece.store(0, std::memory_order_relaxed);
    inParallel(clearTables, (void*)blocks);
    for (size_t i = 0; i < heap.largeCount; i++) heap.large[i].marked.store(0, std::memory_order_relaxed);
    c.cleared = nanoseconds();

    for (size_t i = 0; i < s_roots.count; i++) markRoot(s_roots[i]);
    markAll();
    c.marked = nanoseconds();
    if (settings.repeat) repeatMarking(blocks);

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
    c.weakDone = nanoseconds();

    if (settings.verify) {
        size_t after = checkHeap(blocks, true);
        if (after != markedObjects()) complain("a different number of objects was marked than found", nullptr, nullptr);
        if (settings.verify > 1) fprintf(stderr, "GC %u: %zu objects before, %zu after\n", collector.count.load(), before, after);
    }
    sweep(blocks);
    if (settings.verify) poisonFree(heap.frontier.load(std::memory_order_relaxed));
    c.swept = nanoseconds();
    c.objects = markedObjects();
    c.allocated = heap.sinceCollection.exchange(0, std::memory_order_relaxed);
    runtime->GcDone(2);
}

void Collector::collect(bool isForced) {
    uint32_t seen = count.load(std::memory_order_acquire);
    // A thread that waits here must not keep the others from stopping.
    bool wasCooperative = runtime->EnablePreemptiveGC();
    s_collecting.enter();
    if (isForced || (count.load(std::memory_order_relaxed) == seen && heap.sinceCollection.load(std::memory_order_relaxed) >= heap.budget)) {
        s_cycle = {};
        s_cycle.begin = nanoseconds();
        runtime->SuspendEE(SUSPEND_FOR_GC);
        s_cycle.suspended = nanoseconds();
        isRunning.store(true, std::memory_order_release);
        count.fetch_add(1, std::memory_order_acq_rel);
        collectStopped();
        const Cycle& c = s_cycle;
        last.liveBytes = markedBytes();
        last.freeBytes = c.holeBytes;
        last.heapBytes = c.usedBlocks * BlockSize + c.largeBytes;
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

void Collector::printTotals() {
    fprintf(stderr,
        "GC: %u collections, %.1f ms (stop %.1f, roots %.1f, clear %.1f, mark %.1f, weak %.1f, sweep %.1f), longest %.1f ms; marked %.1f MB in %zu "
        "objects; allocated %.1f MB; %zu blocks ever used, %.1f MB large\n",
        count.load(), (double)totalPause / 1e6, (double)s_sum.suspend / 1e6, (double)s_sum.roots / 1e6, (double)s_sum.clear / 1e6,
        (double)s_sum.mark / 1e6, (double)s_sum.weak / 1e6, (double)s_sum.sweep / 1e6, (double)s_sum.longest / 1e6, mb(s_sum.bytes),
        s_sum.objects, mb(heap.total.load()), heap.frontier.load(), mb(heap.largeBytes));
}
