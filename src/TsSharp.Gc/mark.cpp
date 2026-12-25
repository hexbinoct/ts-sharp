#include "mark.h"
#include <sched.h>
#include <signal.h>

// ---------------------------------------------------------------- Threads

static constexpr int MaxThreads = 64;
static int s_threads = 1, s_started = 1;
static std::atomic<uint32_t> s_round, s_running;
static void (*s_work)(int, void*);
static void* s_argument;

int markingThreads() { return s_threads; }

static void* workerMain(void* index) {
    pthread_setname_np(pthread_self(), "GC");
    uint32_t seen = 0;
    while (true) {
        while (s_round.load(std::memory_order_acquire) == seen) futexWait(s_round, seen);
        seen++;
        s_work((int)(intptr_t)index, s_argument);
        if (s_running.fetch_sub(1, std::memory_order_acq_rel) == 1) futexWake(s_running, 1);
    }
}

static void startThreads() {
    s_threads = settings.threads > MaxThreads ? MaxThreads : settings.threads;
    // The runtime stops threads with signals. These are not meant for ours.
    sigset_t all, before;
    sigfillset(&all);
    pthread_sigmask(SIG_SETMASK, &all, &before);
    for (; s_started < s_threads; s_started++) {
        pthread_t thread;
        if (pthread_create(&thread, nullptr, workerMain, (void*)(intptr_t)s_started) != 0) break;
        pthread_detach(thread);
    }
    pthread_sigmask(SIG_SETMASK, &before, nullptr);
    s_threads = s_started;
}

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

/// Nearly every step of the marking would wait for memory. So everything is touched twice: first to ask for it, and again, some steps
/// later, to use it. In between it waits in a ring.
struct Ring {
    static constexpr uint32_t Size = 16; // a power of two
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
    Ring references; // found in fields; what is on its way is their part of the bitmap
    Ring marked;   // marked; what is on its way are the objects themselves

    void push(Object* object);
    void found(Object* object);
    void visit(Object* object);
    void shareHalf();
    void scan(Object* object);
    bool takeShared();
    void drain();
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

/// A field refers to this object.
ALWAYS_INLINE void Marker::found(Object* object) {
    size_t offset = (size_t)((uint8_t*)object - heap.start);
    if (offset >= HeapSize) return; // null, or an object that is part of the program
    __builtin_prefetch(&heap.bitmap[offset >> 9], 1);
    if (Object* earlier = references.exchange(object)) visit(earlier);
}

/// Marks an object. Whoever sets the bit looks at its fields.
ALWAYS_INLINE void Marker::visit(Object* object) {
    size_t offset = (size_t)((uint8_t*)object - heap.start);
    if (UNLIKELY(offset >= SmallSpaceSize)) {
        if (offset >= HeapSize) return;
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

/// Counts an object, and marks what it refers to.
ALWAYS_INLINE void Marker::scan(Object* object) {
    MethodTable* type = object->type;
    size_t size = object->size(), space = size - 8 + HeaderSize;
    size_t offset = (size_t)((uint8_t*)object - heap.start) - HeaderSize;
    objects++;
    bytes += space;
    if (LIKELY(offset < SmallSpaceSize)) {
        liveBytes[offset >> BlockShift] += (uint32_t)space;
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
    forEachReference(object, size, [this](Object** field) { found(*field); });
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
        for (Object** field = range.from; field < range.to; field++) found(*field);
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

/// Until the private stack and the rings are empty.
void Marker::drain() {
    uint32_t steps = 0;
    while (true) {
        Object* object;
        if (LIKELY(chunk->count)) {
            object = chunk->items[--chunk->count];
            __builtin_prefetch(object);
            __builtin_prefetch((uint8_t*)object + 56);
            if (UNLIKELY((++steps & 63) == 0) && s_idle.load(std::memory_order_relaxed) && !s_available.load(std::memory_order_relaxed)) shareHalf();
        } else if (Chunk* next = chunk->next) {
            freeChunk(chunk);
            chunk = next;
            continue;
        } else {
            // Empty the rings. That can bring new objects onto the stack.
            object = nullptr;
            bool isEmpty = true;
            for (uint32_t i = 0; i < Ring::Size; i++) {
                if (Object* earlier = references.exchange(nullptr)) visit(earlier), isEmpty = false;
            }
            if (chunk->count) continue;
            for (uint32_t i = 0; i < Ring::Size; i++) {
                if (Object* earlier = marked.exchange(nullptr)) scan(earlier), isEmpty = false;
            }
            if (isEmpty) return;
            continue;
        }
        if (Object* earlier = marked.exchange(object)) scan(earlier);
    }
}

void Marker::run() {
    while (true) {
        drain();
        if (takeShared()) continue;
        // Nothing left here. All are done when nobody has any work, and so nobody can make more.
        s_idle.fetch_add(1, std::memory_order_acq_rel);
        for (int spins = 0;; spins++) {
            if (s_available.load(std::memory_order_acquire)) {
                s_idle.fetch_sub(1, std::memory_order_acq_rel);
                break;
            }
            if (s_idle.load(std::memory_order_acquire) == s_threads) return;
            if (spins < 200) __builtin_ia32_pause();
            else sched_yield();
        }
    }
}

// ---------------------------------------------------------------- Interface

size_t liveBytesOf(size_t block) {
    size_t sum = 0;
    for (int i = 0; i < s_threads; i++) sum += s_markers[i].liveBytes[block];
    return sum;
}

void startMarking(size_t blocks) {
    if (s_threads < settings.threads) startThreads();
    for (int i = 0; i < s_threads; i++) {
        Marker& marker = s_markers[i];
        if (!marker.chunk) {
            marker.chunk = newChunk();
            marker.liveBytes = (uint32_t*)reserve((SmallSpaceSize >> BlockShift) * sizeof(uint32_t), PageSize);
            if (!marker.liveBytes) fail("out of address space");
        }
        memset(marker.liveBytes, 0, blocks * sizeof(uint32_t));
        marker.bytes = marker.objects = 0;
    }
}

void markRoot(Object* object) { s_markers[0].visit(object); }

void markAll() {
    if (!s_markers[0].chunk->count && !s_markers[0].chunk->next && !s_available.load(std::memory_order_relaxed)) return;
    s_idle.store(0, std::memory_order_relaxed);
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
