// One collection from start to end, and what belongs to it: finalizers, objects that are part of the program, statistics.
#pragma once
#include "handles.h"
#include "mark.h"

/// For GC.GetGCMemoryInfo.
struct LastCollection {
    size_t liveBytes, heapBytes, freeBytes, pinned, finalizable;
    uint64_t pause, started; // ns
};

struct Collector {
    std::atomic<uint32_t> count;
    std::atomic<bool> isRunning;
    LastCollection last;
    size_t liveAtFull;       // bytes, after the last full collection
    bool isProgramWaiting;   // the program has said how large the heap will be: a compilation, not a server
    uint64_t totalPause, startOfProcess;

    /// Stops all threads and collects. If it was a thread out of budget that asked, and another one has just collected, does nothing.
    void collect(bool isForced);

    void addFinalizable(Object* object);
    void removeFinalizable(Object* object);
    Object* nextToFinalize();
    size_t toFinalize();
    /// Objects in the file of the program. They never die, but their fields can refer to the heap.
    void addProgramObjects(uint8_t* from, uint8_t* to);
    /// How often the program has said how large the heap may become, that a project was loaded, and that one has ended.
    uint32_t sizeHints, endHints;
    void printTotals();
};
extern Collector collector;
