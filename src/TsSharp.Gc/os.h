// Small helpers: memory from the system, a growing array, a lock, settings. No C++ library is used, so that the collector can
// also be linked into a NativeAOT program, which does not have one.
#pragma once
#include <atomic>
#include <errno.h>
#include <linux/futex.h>
#include <pthread.h>
#include <stdio.h>
#include <stdlib.h>
#include <sys/mman.h>
#include <sys/syscall.h>
#include <time.h>
#include <unistd.h>
#include "runtime.h"

#define ALWAYS_INLINE inline __attribute__((always_inline))
#define NEVER_INLINE __attribute__((noinline))
#define LIKELY(x) __builtin_expect(!!(x), 1)
#define UNLIKELY(x) __builtin_expect(!!(x), 0)

[[noreturn]] void fail(const char* message);

/// Address space that costs nothing until it is written to; reads as zero. Nothing is mapped right before or behind it, so that a
/// program that asks for 2 MB pages for "the mapping of the heap" (BatchHeap in ts-sharp does) does not get them for the tables.
inline uint8_t* reserve(size_t size, size_t alignment) {
    constexpr size_t gap = (size_t)2 << 20;
    size_t total = size + alignment + 2 * gap;
    void* p = mmap(nullptr, total, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_NORESERVE, -1, 0);
    if (p == MAP_FAILED) return nullptr;
    uintptr_t start = ((uintptr_t)p + gap + alignment - 1) & ~(alignment - 1);
    munmap(p, start - (uintptr_t)p);
    munmap((void*)(start + size), (uintptr_t)p + total - (start + size));
    return (uint8_t*)start;
}

/// Gives the pages back to the system. They read as zero afterwards.
inline void release(void* start, size_t size) {
    while (size && madvise(start, size, MADV_DONTNEED) != 0) {
        if (errno == EAGAIN) continue;
        memset(start, 0, size); // Locked pages, for one, stay.
        return;
    }
}

/// An array that grows. For the collector's own lists, so its elements are moved with memcpy.
template <typename T> struct List {
    T* items = nullptr;
    size_t count = 0, capacity = 0;

    T& operator[](size_t i) { return items[i]; }
    void clear() { count = 0; }
    void add(const T& item) {
        if (UNLIKELY(count == capacity)) grow(count + 1);
        items[count++] = item;
    }
    T pop() { return items[--count]; }
    /// Gives memory back if there is much more than needed.
    void trim() {
        size_t size = capacity / 4;
        if (size * sizeof(T) < (size_t)1 << 18 || count > size / 2) return;
        if (T* smaller = (T*)realloc((void*)items, size * sizeof(T))) items = smaller, capacity = size;
    }
    void grow(size_t needed) {
        size_t size = capacity ? capacity * 2 : 64;
        while (size < needed) size *= 2;
        T* grown = (T*)realloc((void*)items, size * sizeof(T));
        if (!grown) fail("out of memory for the collector's lists");
        items = grown;
        capacity = size;
    }
};

struct Lock {
    pthread_mutex_t mutex = PTHREAD_MUTEX_INITIALIZER;
    void enter() { pthread_mutex_lock(&mutex); }
    void leave() { pthread_mutex_unlock(&mutex); }
};

struct Locked {
    Lock& lock;
    explicit Locked(Lock& l) : lock(l) { lock.enter(); }
    ~Locked() { lock.leave(); }
};

inline void futexWait(std::atomic<uint32_t>& word, uint32_t expected) {
    syscall(SYS_futex, &word, FUTEX_WAIT_PRIVATE, expected, nullptr, nullptr, 0);
}
inline void futexWake(std::atomic<uint32_t>& word, int count) {
    syscall(SYS_futex, &word, FUTEX_WAKE_PRIVATE, count, nullptr, nullptr, 0);
}

inline uint64_t nanoseconds() {
    timespec t;
    clock_gettime(CLOCK_MONOTONIC, &t);
    return (uint64_t)t.tv_sec * 1000000000 + t.tv_nsec;
}

/// An environment variable with a number, or the default.
inline double setting(const char* name, double byDefault) {
    const char* text = getenv(name);
    return text && *text ? atof(text) : byDefault;
}
