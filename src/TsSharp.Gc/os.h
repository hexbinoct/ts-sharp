// Small helpers: memory from the system, a growing array, a lock, settings. No C++ library is used, so that the collector can
// also be linked into a NativeAOT program, which does not have one.
#pragma once
#include <atomic>
#include <stdio.h>
#include <stdlib.h>
#include "runtime.h"

[[noreturn]] void fail(const char* message);

// linux/os.h, darwin/os.h and windows/os.h have the same functions:
//
//   reserve(size, alignment)   address space that reads as zero, or null. On Linux it can be used at once, and costs nothing until it is written to.
//   unreserve(start, size)     all of what reserve has returned
//   NeedsCommit, commit(start, size)
//                              Windows: before memory is used, even to read it, the system must have been asked for it. False: there is none. Again for
//                              the same memory is allowed. Whole pages. On Linux there is nothing to do.
//   release(start, size)       gives the pages back to the system. They read as zero afterwards, and can be used
//   giveBack(start, size)      the same, but commit comes before the next use. (Windows counts committed memory as used, whether it is there or not.)
//   useHugePages, touch        only of use on Linux
//   addressSpaceLimit          for the process, or ~0
//   physicalMemory             of the machine, or what the process may use of it, if that is less
//   residentMemory             that the process has now
//   Lock, futexWait, futexWake, yield, startThread
//   nanoseconds                a clock that only goes forward
//   processorNanoseconds       of all threads together
//   ProcessCosts, processCosts   so far
#ifdef _WIN32
#include "windows/os.h"
#elif defined(__APPLE__)
#include "darwin/os.h"
#else
#include "linux/os.h"
#endif

#define LIKELY(x) __builtin_expect(!!(x), 1)
#define UNLIKELY(x) __builtin_expect(!!(x), 0)

#ifndef __APPLE__ // darwin/os.h has its own
/// realloc, for who knows the size so far.
inline void* resize(void* memory, size_t, size_t size) { return realloc(memory, size); }
inline void discard(void* memory, size_t) { free(memory); }
#endif

#ifndef TSGC_OWN_BUDGETS
/// The defaults of TSGC_GROWTH, TSGC_MIN_BUDGET_MB and TSGC_FIRST_BUDGET_MB, as measured on Linux.
struct Budgets { static constexpr double Growth = 0.25, Least = 128, First = 288; };
#endif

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
    void giveUp() {
        discard((void*)items, capacity * sizeof(T));
        items = nullptr;
        count = capacity = 0;
    }
    /// Gives memory back if there is much more than needed.
    void trim() {
        size_t size = capacity / 4;
        if (size * sizeof(T) < (size_t)1 << 18 || count > size / 2) return;
        if (T* smaller = (T*)resize((void*)items, capacity * sizeof(T), size * sizeof(T))) items = smaller, capacity = size;
    }
    void grow(size_t needed) {
        size_t size = capacity ? capacity * 2 : 64;
        while (size < needed) size *= 2;
        T* grown = (T*)resize((void*)items, capacity * sizeof(T), size * sizeof(T));
        if (!grown) fail("out of memory for the collector's lists");
        items = grown;
        capacity = size;
    }
};

struct Locked {
    Lock& lock;
    explicit Locked(Lock& l) : lock(l) { lock.enter(); }
    ~Locked() { lock.leave(); }
};

/// An environment variable with a number, or the default.
inline double setting(const char* name, double byDefault) {
    const char* text = getenv(name);
    return text && *text ? atof(text) : byDefault;
}
