// What os.h needs from Linux.
#pragma once
#include <errno.h>
#include <linux/futex.h>
#include <pthread.h>
#include <sched.h>
#include <signal.h>
#include <sys/mman.h>
#include <sys/resource.h>
#include <sys/syscall.h>
#include <time.h>
#include <unistd.h>

#define ALWAYS_INLINE inline __attribute__((always_inline))
#define NEVER_INLINE __attribute__((noinline))

// ---------------------------------------------------------------- Memory

static constexpr bool NeedsCommit = false;
inline bool commit(void*, size_t) { return true; }

inline uint8_t* reserve(size_t size, size_t alignment) {
    // Nothing is mapped right before or behind it, so that a program that asks for 2 MB pages for "the mapping of the heap" (BatchHeap in
    // ts-sharp does) does not get them for the tables.
    constexpr size_t gap = (size_t)2 << 20;
    size_t total = size + alignment + 2 * gap;
    void* p = mmap(nullptr, total, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS | MAP_NORESERVE, -1, 0);
    if (p == MAP_FAILED) return nullptr;
    uintptr_t start = ((uintptr_t)p + gap + alignment - 1) & ~(alignment - 1);
    munmap(p, start - (uintptr_t)p);
    munmap((void*)(start + size), (uintptr_t)p + total - (start + size));
    return (uint8_t*)start;
}
inline void unreserve(void* start, size_t size) { munmap(start, size); }

inline void release(void* start, size_t size) {
    while (size && madvise(start, size, MADV_DONTNEED) != 0) {
        if (errno == EAGAIN) continue;
        memset(start, 0, size); // Locked pages, for one, stay.
        return;
    }
}
inline void giveBack(void* start, size_t size) { release(start, size); }

inline void useHugePages(void* start, size_t size) { madvise(start, (size + 0x1fffff) & ~(size_t)0x1fffff, MADV_HUGEPAGE); }

/// Memory comes from the system now, but nothing is written: another thread may use it already.
ALWAYS_INLINE void touch(uint8_t* p) { __asm__ volatile("lock orl $0, %0" : "+m"(*(uint32_t*)p)); }

inline size_t addressSpaceLimit() {
    rlimit limit;
    return getrlimit(RLIMIT_AS, &limit) == 0 && limit.rlim_cur != RLIM_INFINITY ? (size_t)limit.rlim_cur : ~(size_t)0;
}

inline size_t physicalMemory() {
    static size_t s_size;
    if (s_size) return s_size;
    size_t size = (size_t)sysconf(_SC_PHYS_PAGES) * (size_t)sysconf(_SC_PAGESIZE);
    // A container may allow less. Its limit is at the top of what it can see (version 2 and version 1 of cgroups).
    static const char* const s_limits[] = {"/sys/fs/cgroup/memory.max", "/sys/fs/cgroup/memory/memory.limit_in_bytes"};
    for (const char* path : s_limits) {
        if (FILE* file = fopen(path, "re")) {
            unsigned long long limit;
            if (fscanf(file, "%llu", &limit) == 1 && limit < size) size = (size_t)limit;
            fclose(file);
        }
    }
    return s_size = size;
}

inline size_t residentMemory() {
    unsigned long total = 0, resident = 0;
    if (FILE* file = fopen("/proc/self/statm", "re")) {
        if (fscanf(file, "%lu %lu", &total, &resident) != 2) resident = 0;
        fclose(file);
    }
    return resident * (size_t)sysconf(_SC_PAGESIZE);
}

// ---------------------------------------------------------------- Threads

struct Lock {
    pthread_mutex_t mutex = PTHREAD_MUTEX_INITIALIZER;
    void enter() { pthread_mutex_lock(&mutex); }
    void leave() { pthread_mutex_unlock(&mutex); }
};

inline void futexWait(std::atomic<uint32_t>& word, uint32_t expected) {
    syscall(SYS_futex, &word, FUTEX_WAIT_PRIVATE, expected, nullptr, nullptr, 0);
}
inline void futexWake(std::atomic<uint32_t>& word, int count) {
    syscall(SYS_futex, &word, FUTEX_WAKE_PRIVATE, count, nullptr, nullptr, 0);
}

inline void yield() { sched_yield(); }

inline bool startThread(void (*work)(void*), void* argument) {
    struct Start { void (*work)(void*); void* argument; };
    auto start = (Start*)malloc(sizeof(Start));
    if (!start) return false;
    *start = {work, argument};
    // The runtime stops threads with signals. These are not meant for ours.
    sigset_t all, before;
    sigfillset(&all);
    pthread_sigmask(SIG_SETMASK, &all, &before);
    pthread_t thread;
    bool isStarted = pthread_create(&thread, nullptr, [](void* argument) -> void* {
        Start start = *(Start*)argument;
        free(argument);
        pthread_setname_np(pthread_self(), "GC");
        start.work(start.argument);
        return nullptr;
    }, start) == 0;
    if (isStarted) pthread_detach(thread);
    else free(start);
    pthread_sigmask(SIG_SETMASK, &before, nullptr);
    return isStarted;
}

// ---------------------------------------------------------------- Time

inline uint64_t nanosecondsOf(clockid_t clock) {
    timespec t;
    clock_gettime(clock, &t);
    return (uint64_t)t.tv_sec * 1000000000 + t.tv_nsec;
}
inline uint64_t nanoseconds() { return nanosecondsOf(CLOCK_MONOTONIC); }
inline uint64_t processorNanoseconds() { return nanosecondsOf(CLOCK_PROCESS_CPUTIME_ID); }

struct ProcessCosts { double userSeconds, systemSeconds; size_t pageFaults, peakMemory; }; // memory in MB
inline ProcessCosts processCosts() {
    rusage use;
    getrusage(RUSAGE_SELF, &use);
    return {(double)use.ru_utime.tv_sec + (double)use.ru_utime.tv_usec / 1e6, (double)use.ru_stime.tv_sec + (double)use.ru_stime.tv_usec / 1e6,
        (size_t)use.ru_minflt, (size_t)use.ru_maxrss / 1024};
}
