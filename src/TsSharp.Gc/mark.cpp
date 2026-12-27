#include "mark.h"

// ---------------------------------------------------------------- Threads

static constexpr int MaxThreads = 64;
static int s_threads = 1; // that take part
#ifndef _WIN32
static int s_started = 1;
#endif
static std::atomic<uint32_t> s_round, s_running;
static void (*s_work)(int, void*);
static void* s_argument;

int markingThreads() { return s_threads; }

#ifdef _WIN32
static std::atomic<uint32_t> s_begun, s_joined;
static uint32_t s_roundAtJoin;
#endif

static void workerMain(void* index) {
    uint32_t seen = 0;
#ifdef _WIN32 // see launchMarkingThreads
    uint32_t number = s_begun.fetch_add(1, std::memory_order_acq_rel) + 1;
    for (uint32_t joined; (joined = s_joined.load(std::memory_order_acquire)) < number;) futexWait(s_joined, joined);
    seen = s_roundAtJoin;
    index = (void*)(uintptr_t)number;
#endif
    while (true) {
        while (s_round.load(std::memory_order_acquire) == seen) futexWait(s_round, seen);
        seen++;
        s_work((int)(intptr_t)index, s_argument);
        if (s_running.fetch_sub(1, std::memory_order_acq_rel) == 1) futexWake(s_running, 1);
    }
}

#ifdef _WIN32
/// On Windows, a new thread needs the lock of the system's loader before it gets to our function. A thread that is just ending can hold this lock, and be stopped by
/// a collection, or even begin one. So a collection must not wait for new threads: they are made while the program runs, and a collection takes those that are ready.
void launchMarkingThreads() {
    static std::atomic<bool> s_isLaunched;
    if (s_isLaunched.exchange(true) || settings.threads < 2) return;
    // By a thread of their own, since each takes a while.
    startThread([](void*) {
        int most = settings.threads > MaxThreads ? MaxThreads : settings.threads;
        for (int i = 1; i < most; i++) startThread(workerMain, nullptr);
    }, nullptr);
}

/// At the beginning of a collection.
static void startThreads() {
    uint32_t begun = s_begun.load(std::memory_order_acquire);
    if (begun == s_joined.load(std::memory_order_relaxed)) return;
    s_threads = (int)begun + 1;
    s_roundAtJoin = s_round.load(std::memory_order_relaxed);
    s_joined.store(begun, std::memory_order_release);
    futexWake(s_joined, INT32_MAX);
}
#else
static void startThreads() {
    s_threads = settings.threads > MaxThreads ? MaxThreads : settings.threads;
    while (s_started < s_threads && startThread(workerMain, (void*)(intptr_t)s_started)) s_started++;
    // If the system does not give us all of them, do not ask again: a thread that is created later would take the rounds before for its own.
    s_threads = settings.threads = s_started;
}
#endif

void inParallel(void (*work)(int, void*), void* argument) {
    if (s_threads > 1) {
        s_work = work;
        s_argument = argument;
        s_running.store(s_threads - 1, std::memory_order_relaxed);
        s_round.fetch_add(1, std::memory_order_release);
        futexWake(s_round, s_threads - 1);
    }
    work(0, argument);
    if (s_threads > 1) {
        for (int spins = 0; uint32_t running = s_running.load(std::memory_order_acquire);) {
            if (++spins < 2000) __builtin_ia32_pause();
            else futexWait(s_running, running);
        }
    }
}

// ---------------------------------------------------------------- Work

bool mayGiveUp;
std::atomic<bool> isWanted;

struct SpinLock {
    std::atomic<bool> taken;
    void enter() {
        while (taken.exchange(true, std::memory_order_acquire)) {
            while (taken.load(std::memory_order_relaxed)) __builtin_ia32_pause();
        }
    }
    void leave() { taken.store(false, std::memory_order_release); }
};

/// Part of a large array of references.
struct Range { Object** from; Object** to; };
static constexpr size_t RangeLength = 2048;

static SpinLock s_lock; // for the next four
static Chunk* s_shared;
static Chunk* s_empty;
static List<Range> s_ranges;
static std::atomic<uint32_t> s_available; // shared chunks and ranges
static std::atomic<int> s_idle;

/// Looking at an object would nearly always wait for its memory. So it is touched twice: first to ask for the memory, and again, some
/// steps later, to use it. In between it waits in a ring. (Doing the same for the bitmap costs more than it brings: it is small.)
struct Ring {
    static constexpr uint32_t Size = 64; // a power of two
    Object* items[Size];
    uint32_t at;
    /// Puts an object in, and returns the one that has been there for longest (null at the beginning).
    ALWAYS_INLINE Object* exchange(Object* object) {
        uint32_t i = at++ & (Size - 1);
        Object* oldest = items[i];
        items[i] = object;
        return oldest;
    }
};

struct alignas(128) Marker {
    Chunk* chunk; // the top of the private stack
    uint32_t* liveBytes; // of each block, as far as this thread has marked them
    size_t bytes, objects;
    Ring ring;

    void push(Object* object);
    void visit(Object* object);
    void shareHalf();
    void scan(Object* object);
    bool takeShared();
    bool drain(uint32_t most = ~0u);
    bool runAlone();
    void run();
};
static Marker s_markers[MaxThreads];

static Chunk* newChunk() {
    s_lock.enter();
    Chunk* chunk = s_empty;
    if (chunk) s_empty = chunk->next;
    s_lock.leave();
    if (!chunk) {
        chunk = (Chunk*)malloc(sizeof(Chunk));
        if (!chunk) fail("out of memory while marking");
    }
    chunk->next = nullptr;
    chunk->count = 0;
    return chunk;
}

static void freeChunk(Chunk* chunk) {
    s_lock.enter();
    chunk->next = s_empty;
    s_empty = chunk;
    s_lock.leave();
}

static void share(Chunk* chunk) {
    s_lock.enter();
    chunk->next = s_shared;
    s_shared = chunk;
    s_available.fetch_add(1, std::memory_order_release);
    s_lock.leave();
}

ALWAYS_INLINE void Marker::push(Object* object) {
    if (UNLIKELY(chunk->count == Chunk::Capacity)) {
        Chunk* full = chunk;
        Chunk* fresh = newChunk();
        if (s_threads > 1 && s_available.load(std::memory_order_relaxed) < (uint32_t)s_threads * 2) {
            fresh->next = full->next;
            chunk = fresh;
            share(full);
        } else {
            fresh->next = full;
            chunk = fresh;
        }
    }
    chunk->items[chunk->count++] = object;
}

/// Marks an object. Whoever sets the bit looks at its fields.
ALWAYS_INLINE void Marker::visit(Object* object) {
    size_t offset = (size_t)((uint8_t*)object - heap.start);
    if (UNLIKELY(offset >= heap.smallSize)) {
        if (offset >= heap.heapSize) return; // null, or an object that is part of the program
        LargeObject* l = heap.largeAt(object);
        if (l->marked.load(std::memory_order_relaxed) || l->marked.exchange(1, std::memory_order_relaxed)) return;
        push(object);
        return;
    }
    auto& word = heap.bitmap[offset >> 9];
    uint64_t bit = (uint64_t)1 << ((offset >> 3) & 63);
    if (word.load(std::memory_order_relaxed) & bit) return;
    if (s_threads > 1) {
        if (word.fetch_or(bit, std::memory_order_relaxed) & bit) return;
    } else {
        word.store(word.load(std::memory_order_relaxed) | bit, std::memory_order_relaxed);
    }
    push(object);
}

/// Not a lambda, since Microsoft's compiler has no way to say that one must be inlined.
struct VisitField {
    Marker& marker;
    ALWAYS_INLINE void operator()(Object** field) const { marker.visit(*field); }
};

/// Counts an object, and marks what it refers to.
ALWAYS_INLINE void Marker::scan(Object* object) {
    MethodTable* type = object->type;
    size_t size = object->size(), space = size - 8 + HeaderSize;
    size_t offset = (size_t)((uint8_t*)object - heap.start) - HeaderSize;
    objects++;
    bytes += space;
    if (LIKELY(offset < heap.smallSize)) {
        liveBytes[offset >> BlockShift] += (uint32_t)space;
        // An object of average size is within one word of the map.
        size_t unit = offset >> UsedShift, count = ((offset + space - 1) >> UsedShift) - unit + 1;
        do {
            size_t bit = unit & 63, here = 64 - bit < count ? 64 - bit : count;
            uint64_t mask = (~(uint64_t)0 >> (64 - here)) << bit;
            auto& word = heap.used[unit >> 6]; // (A map for each thread, without atomic operations, marks 8 % faster, but needs 2.3 % more memory.)
            if (s_threads > 1) word.fetch_or(mask, std::memory_order_relaxed);
            else word.store(word.load(std::memory_order_relaxed) | mask, std::memory_order_relaxed);
            unit += here;
            count -= here;
        } while (UNLIKELY(count));
    }
    if (!type->containsPointers()) return;
    if (UNLIKELY(size > RangeLength * sizeof(Object*) * 2) && (type->flags & MethodTable::HasComponentSize) &&
        ((const intptr_t*)type)[-1] > 0) {
        // A long array of references: in pieces, which other threads can take.
        s_lock.enter();
        const intptr_t* series = (const intptr_t*)type - 3;
        auto from = (Object**)((uint8_t*)object + series[1]);
        auto to = (Object**)((uint8_t*)from + series[0] + size);
        for (; from < to; from += RangeLength) {
            s_ranges.add({from, (size_t)(to - from) > RangeLength ? from + RangeLength : to});
            s_available.fetch_add(1, std::memory_order_release);
        }
        s_lock.leave();
        return;
    }
    forEachReference(object, size, VisitField{*this});
}

bool Marker::takeShared() {
    if (!s_available.load(std::memory_order_relaxed)) return false;
    Range range = {};
    Chunk* taken = nullptr;
    s_lock.enter();
    if (s_ranges.count) {
        range = s_ranges.pop();
        s_available.fetch_sub(1, std::memory_order_relaxed);
    } else if (s_shared) {
        taken = s_shared;
        s_shared = taken->next;
        s_available.fetch_sub(1, std::memory_order_relaxed);
    }
    s_lock.leave();
    if (range.from) {
        for (Object** field = range.from; field < range.to; field++) visit(*field);
        return true;
    }
    if (!taken) return false;
    // Only called when the private stack is empty.
    taken->next = nullptr;
    freeChunk(chunk);
    chunk = taken;
    return true;
}

/// Half of the top chunk for others. Waiting for a full one would leave them idle where the heap is deep and narrow.
void Marker::shareHalf() {
    if (Chunk* next = chunk->next) {
        chunk->next = next->next;
        share(next);
        return;
    }
    uint32_t half = chunk->count / 2;
    if (half < 16) return;
    Chunk* gift = newChunk();
    memcpy(gift->items, chunk->items, half * sizeof(Object*)); // the older ones: more hangs on them
    gift->count = half;
    chunk->count -= half;
    memmove(chunk->items, chunk->items + half, chunk->count * sizeof(Object*));
    share(gift);
}

/// Until the private stack and the ring are empty: then it returns true. Or until this many objects were taken from the stack.
bool Marker::drain(uint32_t most) {
    uint32_t steps = 0;
    while (steps < most) {
        Object* object;
        if (LIKELY(chunk->count)) {
            object = chunk->items[--chunk->count];
            __builtin_prefetch(object);
            __builtin_prefetch((uint8_t*)object + 56);
            __builtin_prefetch(&heap.used[((size_t)((uint8_t*)object - heap.start) & (SmallSpaceSize - 1)) >> (UsedShift + 6)], 1);
            if (UNLIKELY((++steps & 63) == 0) && s_idle.load(std::memory_order_relaxed) && !s_available.load(std::memory_order_relaxed)) shareHalf();
        } else if (Chunk* next = chunk->next) {
            freeChunk(chunk);
            chunk = next;
            continue;
        } else {
            // Empty the ring. That can bring new objects onto the stack.
            object = nullptr;
            bool isEmpty = true;
            for (uint32_t i = 0; i < Ring::Size; i++) {
                if (Object* earlier = ring.exchange(nullptr)) scan(earlier), isEmpty = false;
            }
            if (isEmpty) return true;
            continue;
        }
        if (Object* earlier = ring.exchange(object)) scan(earlier);
    }
    return false;
}

/// To wake the other threads and wait for them takes 0.05 ms, and some milliseconds if all processors are busy. Often there is less to
/// do than that: a small heap, the objects of a finalizer. Returns whether all is done.
bool Marker::runAlone() {
    constexpr uint32_t Most = 2000;
    for (int i = 0; i < 8; i++) {
        if (!drain(Most)) return false;
        if (!takeShared()) return true;
    }
    return false;
}

void Marker::run() {
    while (true) {
        if (UNLIKELY(mayGiveUp)) {
            while (!isWanted.load(std::memory_order_relaxed) && !drain(1000)) {}
            if (isWanted.load(std::memory_order_relaxed)) return;
        } else {
            drain();
        }
        if (takeShared()) continue;
        // Nothing left here. All are done when nobody has any work, and so nobody can make more.
        s_idle.fetch_add(1, std::memory_order_acq_rel);
        for (int spins = 0;; spins++) {
            if (s_available.load(std::memory_order_acquire)) {
                s_idle.fetch_sub(1, std::memory_order_acq_rel);
                break;
            }
            if (s_idle.load(std::memory_order_acquire) == s_threads) return;
            if (UNLIKELY(mayGiveUp) && isWanted.load(std::memory_order_relaxed)) return;
            if (spins < 200) __builtin_ia32_pause();
            else yield();
        }
    }
}

// ---------------------------------------------------------------- Cards

static std::atomic<size_t> s_nextBundle;
static size_t s_bundles;
static std::atomic<size_t> s_cards;

/// With aging, a card counts for two collections, since what it refers to can be collected by both. The first one moves it to a second table.
template <typename Visit> static void forEachDirtyOfTwo(size_t address, Visit visit) {
    uint8_t& bundle = heap.bundles[address >> BundleShift];
    uint8_t& bundleBefore = heap.bundlesBefore[address >> BundleShift];
    if (!bundle && !bundleBefore) return;
    bundleBefore = bundle;
    bundle = 0;
    uint8_t* cards = heap.cards + (address >> CardShift);
    uint8_t* before = heap.cardsBefore + (address >> CardShift);
    constexpr size_t PerBundle = (size_t)1 << (BundleShift - CardShift), PerBlock = BlockSize >> CardShift;
    for (size_t i = 0; i < PerBundle;) {
        if (i % 8 == 0 && !(*(uint64_t*)(cards + i) | *(uint64_t*)(before + i))) {
            i += 8;
            continue;
        }
        if (!(cards[i] | before[i])) {
            i++;
            continue;
        }
        size_t first = i, end = (i / PerBlock + 1) * PerBlock;
        for (; i < end && (cards[i] | before[i]); i++) {
            before[i] = cards[i];
            cards[i] = 0;
        }
        s_cards.fetch_add(i - first, std::memory_order_relaxed);
        visit((uint8_t*)address + (first << CardShift), (uint8_t*)address + (i << CardShift));
    }
}

/// Calls visit(from, to) for each stretch of memory whose cards are set, and clears them. A stretch ends where a block does.
template <typename Visit> static void forEachDirty(size_t firstBundle, Visit visit) {
    size_t address = (size_t)heap.start + (firstBundle << BundleShift);
    uint8_t& bundle = heap.bundles[address >> BundleShift];
    if (heap.cardsBefore) {
        forEachDirtyOfTwo(address, visit);
        return;
    }
    if (!bundle) return;
    bundle = 0;
    uint8_t* cards = heap.cards + (address >> CardShift);
    constexpr size_t PerBundle = (size_t)1 << (BundleShift - CardShift), PerBlock = BlockSize >> CardShift;
    for (size_t i = 0; i < PerBundle;) {
        if (i % 8 == 0 && !*(uint64_t*)(cards + i)) {
            i += 8;
            continue;
        }
        if (!cards[i]) {
            i++;
            continue;
        }
        size_t first = i, end = (i / PerBlock + 1) * PerBlock;
        for (; i < end && cards[i]; i++) cards[i] = 0;
        s_cards.fetch_add(i - first, std::memory_order_relaxed);
        visit((uint8_t*)address + (first << CardShift), (uint8_t*)address + (i << CardShift));
    }
}

/// In LargeObject::marked. Counts as marked.
static constexpr uint8_t SeenByCards = 2;

static void markFromBundle(Marker& marker, size_t bundle) {
    forEachDirty(bundle, [&](uint8_t* from, uint8_t* to) {
        auto visit = [&](Object** field) { marker.visit(*field); };
        if (heap.isLarge(from)) {
            LargeObject* l = heap.largeAt(from);
            // A stretch can be more than one object. It begins at a card, objects begin at pages.
            for (uint8_t* p = from; p < to; p = (uint8_t*)(((uintptr_t)p & ~(uintptr_t)(PageSize - 1)) + PageSize)) {
                LargeObject* here = heap.largeAt(p);
                if (!here || (here == l && p != from)) continue;
                l = here;
                if (!l->marked.load(std::memory_order_relaxed)) continue;
                Object* object = l->object();
                if (!object->type->containsPointers()) continue;
                size_t size = object->size();
                auto map = (const intptr_t*)object->type;
                if (map[-1] == 1) { // one row of references, the usual case: only the part that was written to
                    auto first = (Object**)((uint8_t*)object + map[-2]);
                    auto last = (Object**)((uint8_t*)first + map[-3] + size);
                    if ((uint8_t*)first < from) first = (Object**)from;
                    if ((uint8_t*)last > to) last = (Object**)to;
                    for (; first < last; first++) visit(first);
                } else if (l->marked.exchange(SeenByCards, std::memory_order_relaxed) != SeenByCards) {
                    forEachReference(object, size, visit); // all of it, once
                }
            }
            return;
        }
        // The object in which the stretch begins can be one from before.
        uint8_t* at = heap.previousBit(from);
        if (!at) at = heap.nextBit(from, heap.blockStart(heap.blockOf(from) + 1));
        for (; at && at - HeaderSize < to; at = heap.nextBit(at + 8, heap.blockStart(heap.blockOf(from) + 1))) {
            auto object = (Object*)at;
            if (object->type->containsPointers()) forEachReference(object, object->size(), visit);
        }
    });
}

static size_t countBundles(size_t blocks) {
    // Those of the small space, then those of the large one.
    return ((blocks << BlockShift) + ((size_t)1 << BundleShift) - 1) >> BundleShift;
}

template <typename Work> static void forEachBundle(Work work) {
    size_t large = ((size_t)(heap.largeFrontier - heap.largeStart()) + ((size_t)1 << BundleShift) - 1) >> BundleShift;
    for (size_t i; (i = s_nextBundle.fetch_add(1, std::memory_order_relaxed)) < s_bundles + large;) {
        work(i < s_bundles ? i : (SmallSpaceSize >> BundleShift) + i - s_bundles);
    }
}

void markFromCards(size_t blocks) {
    s_bundles = countBundles(blocks);
    s_nextBundle.store(0, std::memory_order_relaxed);
    s_cards.store(0, std::memory_order_relaxed);
    s_idle.store(0, std::memory_order_relaxed);
    inParallel([](int thread, void*) {
        forEachBundle([&](size_t bundle) { markFromBundle(s_markers[thread], bundle); });
        s_markers[thread].run();
    }, nullptr);
    for (size_t i = 0; i < heap.largeCount; i++) {
        if (heap.large[i].marked.load(std::memory_order_relaxed) == SeenByCards) heap.large[i].marked.store(1, std::memory_order_relaxed);
    }
}

void clearCards(size_t blocks) {
    s_bundles = countBundles(blocks);
    s_nextBundle.store(0, std::memory_order_relaxed);
    inParallel([](int, void*) {
        forEachBundle([](size_t bundle) { forEachDirty(bundle, [](uint8_t*, uint8_t*) {}); });
    }, nullptr);
}

size_t cardsSeen() { return s_cards.load(); }

// ---------------------------------------------------------------- Interface

size_t liveBytesOf(size_t block) {
    size_t sum = 0;
    for (int i = 0; i < s_threads; i++) sum += s_markers[i].liveBytes[block];
    return UNLIKELY(sum > BlockSize) ? BlockSize : sum; // countOld counts in units of 16 bytes.
}

void startMarking(size_t blocks, bool isPartial) {
    if (s_threads < settings.threads) startThreads();
    for (int i = 0; i < s_threads; i++) {
        Marker& marker = s_markers[i];
        if (!marker.chunk) {
            marker.chunk = newChunk();
            marker.liveBytes = (uint32_t*)reserve((heap.smallSize >> BlockShift) * sizeof(uint32_t), PageSize);
            if (!marker.liveBytes) fail("out of address space");
        }
        if (!commit(marker.liveBytes, blocks * sizeof(uint32_t))) fail("out of memory for its tables");
        if (isPartial) continue;
        memset(marker.liveBytes, 0, blocks * sizeof(uint32_t));
        marker.bytes = marker.objects = 0;
    }
}

void countOld(size_t block, size_t bytes, size_t objects) {
    s_markers[0].liveBytes[block] = (uint32_t)bytes;
    __atomic_fetch_add(&s_markers[0].bytes, bytes, __ATOMIC_RELAXED);
    __atomic_fetch_add(&s_markers[0].objects, objects, __ATOMIC_RELAXED);
}

void countOldLarge(size_t bytes) {
    s_markers[0].bytes += bytes;
    s_markers[0].objects++;
}

void forgetWork() {
    for (int i = 0; i < s_threads; i++) {
        Marker& marker = s_markers[i];
        while (Chunk* next = marker.chunk->next) {
            marker.chunk->next = next->next;
            freeChunk(next);
        }
        marker.chunk->count = 0;
        marker.ring = {};
    }
    while (Chunk* chunk = s_shared) {
        s_shared = chunk->next;
        freeChunk(chunk);
    }
    s_ranges.clear();
    s_available.store(0, std::memory_order_relaxed);
}

void freeChunks() {
    while (Chunk* chunk = s_empty) {
        s_empty = chunk->next;
        free(chunk);
    }
}

void markRoot(Object* object) { s_markers[0].visit(object); }

void markAll() {
    if (!s_markers[0].chunk->count && !s_markers[0].chunk->next && !s_available.load(std::memory_order_relaxed)) return;
    s_idle.store(0, std::memory_order_relaxed);
    if (s_threads > 1 && s_markers[0].runAlone()) return;
    // The roots are all with the first thread. Give the others something to begin with.
    if (s_threads > 1) {
        Marker& first = s_markers[0];
        while (first.chunk->next) {
            Chunk* next = first.chunk->next;
            first.chunk->next = next->next;
            share(next);
        }
    }
    inParallel([](int thread, void*) { s_markers[thread].run(); }, nullptr);
}

size_t markedBytes() {
    size_t sum = 0;
    for (int i = 0; i < s_threads; i++) sum += s_markers[i].bytes;
    return sum;
}

size_t markedObjects() {
    size_t sum = 0;
    for (int i = 0; i < s_threads; i++) sum += s_markers[i].objects;
    return sum;
}
