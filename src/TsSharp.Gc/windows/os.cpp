// The functions of os.h for Windows 10 and later.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#ifndef _WIN32_WINNT
#define _WIN32_WINNT 0x0A00
#endif
#include <windows.h>
#include <psapi.h> // K32GetProcessMemoryInfo, which is in kernel32
#include <stdio.h>
#include <stdlib.h>
#include "os.h"

[[noreturn]] void fail(const char* message);

// ---------------------------------------------------------------- Memory

uint8_t* reserve(size_t size, size_t alignment) {
    constexpr size_t granularity = 64 << 10; // where VirtualAlloc begins
    size_t more = alignment > granularity ? alignment : 0;
    void* p = VirtualAlloc(nullptr, size + more, MEM_RESERVE, PAGE_READWRITE);
    // A part of a reservation cannot be given up, so what is in front of the aligned address stays. It is only address space.
    return (uint8_t*)(((uintptr_t)p + (more ? alignment - 1 : 0)) & ~(uintptr_t)(more ? alignment - 1 : 0));
}

void unreserve(void* start, size_t) {
    MEMORY_BASIC_INFORMATION info;
    if (VirtualQuery(start, &info, sizeof(info))) VirtualFree(info.AllocationBase, 0, MEM_RELEASE);
}

static bool commitNow(void* start, size_t size) { return !size || VirtualAlloc(start, size, MEM_COMMIT, PAGE_READWRITE); }

bool commit(void* start, size_t size) {
#ifdef TSGC_FAULT_COMMIT_EVERY // To see that the heap goes on when the system refuses memory: for blocks, for what the tables have for them, for some large objects.
    static std::atomic<uint32_t> s_count;
    if (size % (32 << 10) == 0 && ++s_count % TSGC_FAULT_COMMIT_EVERY == 0) return false;
#endif
    return commitNow(start, size);
}

void giveBack(void* start, size_t size) {
    // Size 0 would mean the whole reservation.
    if (size && !VirtualFree(start, size, MEM_DECOMMIT)) fail("the system does not take memory back");
}

void release(void* start, size_t size) {
    giveBack(start, size);
    // There is no single call for this: MEM_RESET leaves the old contents, or part of them. All threads that could look are stopped, or do not know
    // of this memory. That another program takes it in between is possible only at the very end of memory.
    if (!commitNow(start, size)) fail("out of memory: the system did not give back what it had taken");
}

size_t physicalMemory() {
    static size_t s_size;
    if (s_size) return s_size;
    MEMORYSTATUSEX status;
    status.dwLength = sizeof(status);
    size_t size = GlobalMemoryStatusEx(&status) ? (size_t)status.ullTotalPhys : (size_t)4 << 30;
    // A job (that is also what a container is) may allow less.
    BOOL isInJob = FALSE;
    JOBOBJECT_EXTENDED_LIMIT_INFORMATION job;
    if (IsProcessInJob(GetCurrentProcess(), nullptr, &isInJob) && isInJob &&
        QueryInformationJobObject(nullptr, JobObjectExtendedLimitInformation, &job, sizeof(job), nullptr)) {
        DWORD flags = job.BasicLimitInformation.LimitFlags;
        if ((flags & JOB_OBJECT_LIMIT_JOB_MEMORY) && job.JobMemoryLimit < size) size = job.JobMemoryLimit;
        if ((flags & JOB_OBJECT_LIMIT_PROCESS_MEMORY) && job.ProcessMemoryLimit < size) size = job.ProcessMemoryLimit;
        if ((flags & JOB_OBJECT_LIMIT_WORKINGSET) && job.BasicLimitInformation.MaximumWorkingSetSize < size) size = job.BasicLimitInformation.MaximumWorkingSetSize;
    }
    return s_size = size;
}

static PROCESS_MEMORY_COUNTERS memoryCounters() {
    PROCESS_MEMORY_COUNTERS counters = {};
    K32GetProcessMemoryInfo(GetCurrentProcess(), &counters, sizeof(counters));
    return counters;
}

size_t residentMemory() { return memoryCounters().WorkingSetSize; }

// ---------------------------------------------------------------- Threads

static_assert(sizeof(SRWLOCK) == sizeof(void*));
void Lock::enter() { AcquireSRWLockExclusive((SRWLOCK*)&slimLock); }
void Lock::leave() { ReleaseSRWLockExclusive((SRWLOCK*)&slimLock); }

void futexWait(std::atomic<uint32_t>& word, uint32_t expected) { WaitOnAddress(&word, &expected, sizeof(expected), INFINITE); }

void futexWake(std::atomic<uint32_t>& word, int count) {
    // "Several, but not all" does not exist. Who wakes for nothing looks again, and waits.
    if (count == 1) WakeByAddressSingle(&word);
    else WakeByAddressAll(&word);
}

void yield() { SwitchToThread(); }

bool startThread(void (*work)(void*), void* argument) {
    struct Start { void (*work)(void*); void* argument; };
    auto start = (Start*)malloc(sizeof(Start));
    if (!start) return false;
    *start = {work, argument};
    // The program's own threads have a stack of 256 MB, which is only address space, but these need next to nothing.
    HANDLE thread = CreateThread(nullptr, 256 << 10, [](void* argument) -> DWORD {
        Start start = *(Start*)argument;
        free(argument);
        start.work(start.argument);
        return 0;
    }, start, STACK_SIZE_PARAM_IS_A_RESERVATION, nullptr);
    if (!thread) {
        free(start);
        return false;
    }
    SetThreadDescription(thread, L"GC");
    CloseHandle(thread);
    return true;
}

// ---------------------------------------------------------------- Time

uint64_t nanoseconds() {
    static uint64_t s_frequency;
    LARGE_INTEGER value;
    if (!s_frequency) {
        QueryPerformanceFrequency(&value);
        s_frequency = (uint64_t)value.QuadPart;
    }
    QueryPerformanceCounter(&value);
    auto ticks = (uint64_t)value.QuadPart;
    return ticks / s_frequency * 1000000000 + ticks % s_frequency * 1000000000 / s_frequency;
}

static uint64_t nanosecondsOf(FILETIME time) { return (((uint64_t)time.dwHighDateTime << 32) + time.dwLowDateTime) * 100; }

uint64_t processorNanoseconds() {
    FILETIME created, ended, system, user;
    return GetProcessTimes(GetCurrentProcess(), &created, &ended, &system, &user) ? nanosecondsOf(system) + nanosecondsOf(user) : 0;
}

ProcessCosts processCosts() {
    FILETIME created, ended, system = {}, user = {};
    GetProcessTimes(GetCurrentProcess(), &created, &ended, &system, &user);
    PROCESS_MEMORY_COUNTERS memory = memoryCounters();
    return {(double)nanosecondsOf(user) / 1e9, (double)nanosecondsOf(system) / 1e9, memory.PageFaultCount, memory.PeakWorkingSetSize >> 20};
}
