// What ../os.h needs from Windows. The functions are in os.cpp, so that the rest of the collector does not see windows.h, which has names of
// its own for nearly everything.
#pragma once
#include <atomic>
#include <stddef.h>
#include <stdint.h>
#include <string.h>
#include <type_traits>
#include "msvc.h"

// ---------------------------------------------------------------- Memory

/// Address space is one thing, memory in it another: "committed" memory is what the system has promised, and the sum of all promises is limited.
/// Reading or writing what is not committed is an access violation. A page still costs memory only when it is first touched.
static constexpr bool NeedsCommit = true;
uint8_t* reserve(size_t size, size_t alignment);
void unreserve(void* start, size_t size);
bool commit(void* start, size_t size);
void release(void* start, size_t size);
void giveBack(void* start, size_t size);

/// Windows has them only for programs with a right that users do not have.
inline void useHugePages(void*, size_t) {}
inline void touch(uint8_t*) {}

inline size_t addressSpaceLimit() { return ~(size_t)0; }
size_t physicalMemory();
size_t residentMemory();

// ---------------------------------------------------------------- Threads

struct Lock {
    void* slimLock = nullptr; // SRWLOCK
    void enter();
    void leave();
};

void futexWait(std::atomic<uint32_t>& word, uint32_t expected);
void futexWake(std::atomic<uint32_t>& word, int count);
void yield();
bool startThread(void (*work)(void*), void* argument);

// ---------------------------------------------------------------- Time

uint64_t nanoseconds();
uint64_t processorNanoseconds();
struct ProcessCosts { double userSeconds, systemSeconds; size_t pageFaults, peakMemory; }; // memory in MB
ProcessCosts processCosts();
