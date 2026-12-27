// What os.h needs from macOS on Apple silicon. See docs/GC-MACOS.md.
#pragma once
#include <errno.h>
#include <mach/mach.h>
#include <os/os_sync_wait_on_address.h>
#include <pthread.h>
#include <sched.h>
#include <signal.h>
#include <sys/mman.h>
#include <sys/resource.h>
#include <sys/sysctl.h>
#include <time.h>
#include <unistd.h>

#define ALWAYS_INLINE inline __attribute__((always_inline))
#define NEVER_INLINE __attribute__((noinline))

// ---------------------------------------------------------------- Instructions that the shared files name as x64 has them

// "yield" does nothing on these processors; "isb" waits for some ten nanoseconds.
#define __builtin_ia32_pause() __asm__ volatile("isb" ::: "memory")
#define __builtin_ia32_clflush(p) __asm__ volatile("dc civac, %0" :: "r"(p) : "memory")
#define __builtin_ia32_mfence() __asm__ volatile("dsb ish" ::: "memory")
/// A clock with a fixed frequency (24 MHz or 1 GHz). Only for statistics, which measure the frequency.
#define __builtin_ia32_rdtsc() ticksOfClock()
ALWAYS_INLINE uint64_t ticksOfClock() {
    uint64_t ticks;
    __asm__ volatile("mrs %0, cntvct_el0" : "=r"(ticks));
    return ticks;
}

// ---------------------------------------------------------------- When to collect (docs/GC-MACOS.md, "When to collect")

#define TSGC_OWN_BUDGETS
struct Budgets { static constexpr double Growth = 0.375, Least = 256, First = 576; }; // MB

// ---------------------------------------------------------------- Memory

/// The system's pages. The collector's own PageSize is 4 KB.
static constexpr size_t SystemPage = 16 << 10;

static constexpr bool NeedsCommit = false;
inline bool commit(void*, size_t) { return true; }

inline uint8_t* reserve(size_t size, size_t alignment) {
    if (alignment < SystemPage) alignment = SystemPage;
    size = (size + SystemPage - 1) & ~(SystemPage - 1);
    size_t total = size + alignment;
    void* p = mmap(nullptr, total, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANON | MAP_NORESERVE, -1, 0);
    if (p == MAP_FAILED) return nullptr;
    uintptr_t start = ((uintptr_t)p + alignment - 1) & ~(alignment - 1);
    if (start != (uintptr_t)p) munmap(p, start - (uintptr_t)p);
    if (size_t behind = (uintptr_t)p + total - (start + size)) munmap((void*)(start + size), behind);
    return (uint8_t*)start;
}
inline void unreserve(void* start, size_t size) { munmap(start, size); }

/// madvise does not promise zeros here (neither MADV_DONTNEED nor MADV_FREE), so whole pages are replaced by new ones. The rest is cleared.
inline void release(void* start, size_t size) {
    auto from = (uintptr_t)start, to = from + size;
    uintptr_t first = (from + SystemPage - 1) & ~(SystemPage - 1), last = to & ~(SystemPage - 1);
    if (first >= last || mmap((void*)first, last - first, PROT_READ | PROT_WRITE, MAP_FIXED | MAP_PRIVATE | MAP_ANON | MAP_NORESERVE, -1, 0) == MAP_FAILED) {
        memset(start, 0, size);
        return;
    }
    memset(start, 0, first - from);
    memset((void*)last, 0, to - last);
}
inline void giveBack(void* start, size_t size) { release(start, size); }

inline void useHugePages(void*, size_t) {}

/// Memory comes from the system now, but nothing is changed: another thread may use it already.
ALWAYS_INLINE void touch(uint8_t* p) { __atomic_fetch_or((uint32_t*)p, 0, __ATOMIC_RELAXED); }

inline size_t addressSpaceLimit() {
    rlimit limit;
    return getrlimit(RLIMIT_AS, &limit) == 0 && limit.rlim_cur != RLIM_INFINITY ? (size_t)limit.rlim_cur : ~(size_t)0;
}

inline size_t physicalMemory() {
    static size_t s_size;
    if (s_size) return s_size;
    uint64_t size = 0;
    size_t length = sizeof(size);
    if (sysctlbyname("hw.memsize", &size, &length, nullptr, 0) != 0 || !size) size = (uint64_t)8 << 30;
    return s_size = (size_t)size;
}

inline size_t residentMemory() {
    mach_task_basic_info info;
    mach_msg_type_number_t count = MACH_TASK_BASIC_INFO_COUNT;
    return task_info(mach_task_self(), MACH_TASK_BASIC_INFO, (task_info_t)&info, &count) == KERN_SUCCESS ? (size_t)info.resident_size : 0;
}

/// For List. malloc keeps large blocks that were freed, with their memory: hundreds of MB when lists grow and shrink with each collection.
/// So these come from the system, and go back to it. The size so far tells which kind it is.
static constexpr size_t LargeList = 256 << 10;
inline void discard(void* memory, size_t size) {
    if (size >= LargeList) munmap(memory, size);
    else free(memory);
}
inline void* resize(void* memory, size_t before, size_t size) {
    if (before < LargeList && size < LargeList) return realloc(memory, size);
    void* moved;
    if (size < LargeList) moved = malloc(size);
    else if ((moved = mmap(nullptr, size, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANON, -1, 0)) == MAP_FAILED) moved = nullptr;
    if (!moved) return nullptr;
    if (memory) memcpy(moved, memory, before < size ? before : size);
    discard(memory, before);
    return moved;
}

// ---------------------------------------------------------------- Threads

struct Lock {
    pthread_mutex_t mutex = PTHREAD_MUTEX_INITIALIZER;
    void enter() { pthread_mutex_lock(&mutex); }
    void leave() { pthread_mutex_unlock(&mutex); }
};

inline void futexWait(std::atomic<uint32_t>& word, uint32_t expected) {
    os_sync_wait_on_address(&word, expected, sizeof(uint32_t), OS_SYNC_WAIT_ON_ADDRESS_NONE);
}
/// Wakes one, or all: a few too many do no harm, everyone who waits looks again.
inline void futexWake(std::atomic<uint32_t>& word, int count) {
    if (count == 1) os_sync_wake_by_address_any(&word, sizeof(uint32_t), OS_SYNC_WAKE_BY_ADDRESS_NONE);
    else if (count > 1) os_sync_wake_by_address_all(&word, sizeof(uint32_t), OS_SYNC_WAKE_BY_ADDRESS_NONE);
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
        pthread_setname_np("GC");
        start.work(start.argument);
        return nullptr;
    }, start) == 0;
    if (isStarted) pthread_detach(thread);
    else free(start);
    pthread_sigmask(SIG_SETMASK, &before, nullptr);
    return isStarted;
}

// ---------------------------------------------------------------- Time

inline uint64_t nanoseconds() { return clock_gettime_nsec_np(CLOCK_UPTIME_RAW); }
inline uint64_t processorNanoseconds() { return clock_gettime_nsec_np(CLOCK_PROCESS_CPUTIME_ID); }

struct ProcessCosts { double userSeconds, systemSeconds; size_t pageFaults, peakMemory; }; // memory in MB
inline ProcessCosts processCosts() {
    rusage use;
    getrusage(RUSAGE_SELF, &use);
    return {(double)use.ru_utime.tv_sec + (double)use.ru_utime.tv_usec / 1e6, (double)use.ru_stime.tv_sec + (double)use.ru_stime.tv_usec / 1e6,
        (size_t)use.ru_minflt, (size_t)use.ru_maxrss >> 20}; // ru_maxrss is in bytes here
}
