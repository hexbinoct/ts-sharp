// What the recorder (recorder.cpp) writes and the analysis (analyze.cpp, markbench.cpp) reads.
#pragma once
#include <stdint.h>

// One object, in the order of allocation within its chunk. 8 bytes.
struct Obj
{
    uint32_t size8 : 26; // in units of 8 bytes, with the header
    uint32_t pad : 3;    // unused bytes at the end, of a string or an array
    uint32_t hash : 1;   // had a hash code in its header when last seen
    uint32_t sync : 1;   // had an entry in the table of locks (or was locked at that moment)
    uint32_t : 1;
    uint16_t type;
    uint16_t death; // number of the trace that found it dead; Alive if none did
};
static_assert(sizeof(Obj) == 8);
constexpr uint16_t Alive = 0xFFFF;

enum Phase : uint8_t { PhaseOther, PhaseParse, PhaseBind, PhaseCheck, PhaseEmit, PhaseServer, PhaseCount };

// A run of objects that one thread allocated one after the other: at most 8 KB, or one larger object.
struct Chunk
{
    uint64_t start; // address
    uint64_t end;   // address behind the last object
    uint64_t clock; // bytes that all threads had allocated before this chunk
    uint64_t firstObj;
    uint32_t count;
    uint16_t birth; // the number of the next trace
    uint8_t thread;
    uint8_t phase;
};
static_assert(sizeof(Chunk) == 40);

struct TraceInfo
{
    uint64_t clock;  // bytes allocated
    uint64_t nanos;  // since the start, without the time that the traces took
    uint64_t traceNanos;
    uint64_t liveBytes, liveObjects;
    uint64_t newBytes, newObjects;           // allocated since the last trace
    uint64_t newLiveBytes, newLiveObjects;   // of these, still in use
    uint64_t oldBytes;                       // in use among the older ones
    uint64_t edges;                          // references that are not null
    uint64_t oldToYoungEdges, oldToYoungObjects, oldToYoungPages;
    uint32_t stackRoots, interiorRoots;
    uint32_t handles[16];                    // by type, in use
    uint32_t finalizable, finalizableDead;
    uint32_t induced;                        // the program asked for it
    // Cards: runs of 512 bytes or 2 KB of older chunks with a store since the last trace; live objects on the latter, with references.
    uint64_t dirty512, dirty2K, dirtyObjects, dirtyBytes;
    // What a collector would do that keeps its marks ("sticky"), and only looks at new objects and at old ones on cards of 2 KB with a
    // store: the bytes that count as in use, with old objects that are dead; what it marks; whether it looked at everything.
    uint64_t stickyBytes, stickyMarked, stickyFull;
    uint64_t stores, storesOldToYoung, storesNull, bulkMoves, bulkRefs, checkedStoresOutside;
};

struct TypeInfo
{
    uint64_t address; // relative to the start of the executable
    uint32_t flags, baseSize;
};

// Followed by Obj[objects], Chunk[chunks], TraceInfo[traces], TypeInfo[types].
struct LogHeader
{
    char magic[8];
    uint64_t objects, chunks, traces, types;
    uint64_t interval, heapBase, sampling; // one chunk region of so many was recorded
    uint64_t frozenBytes, frozenObjects;
};

// A copy of the heap at one trace, for markbench.cpp. At their original addresses: the heap (pages without a live object are
// holes in the file) and the memory with the type descriptions.
struct ImageHeader
{
    char magic[8];
    uint64_t trace, heapStart, heapEnd, typesStart, typesEnd;
    uint64_t roots, liveObjects, liveBytes;
    uint64_t rootsOffset, bitmapOffset, typesOffset, heapOffset; // the bitmap has a bit per 8 bytes of heap: live objects
};
