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
    size_t liveAtEnd;        // after the last one because a project had ended
    /// A project has ended. If the last collection came shortly before, little is new, but what it found alive is garbage now.
    bool isWorthIt() const;
    /// The program is a language server, and says so before it does anything else. It waits for the user most of the time, and then has the time
    /// for collections; what an edit makes dies with the next one. The first collection after that switches the write barriers on.
    void becomeServer();
    bool ages() const { return settings.aging && !isCompilation; }
    bool isCompilation;      // the process ends when it is done, so it need not give memory back
    uint64_t totalPause, startOfProcess;

    enum Reason { Budget, NewObjects, Everything, GiveBack };
    uint32_t givenUp; // collections
    /// Stops all threads and collects. If the program is idle, a full collection with aging is given up as soon as a thread wants to go on.
    /// If it was a thread out of budget that asked, and another one has just collected, does nothing.
    void collect(Reason reason, bool isIdle = false);

    void addFinalizable(Object* object);
    void removeFinalizable(Object* object);
    Object* nextToFinalize();
    size_t toFinalize();
    /// Objects in the file of the program. They never die, but their fields can refer to the heap.
    void addProgramObjects(uint8_t* from, uint8_t* to);
    bool wasAsked;     // The program has looked which collector it has, as GcHints does before it gives any.
    uint32_t endHints; // how often the program has said that a project has ended
    void printTotals();
};
extern Collector collector;
