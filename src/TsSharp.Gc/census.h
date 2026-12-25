// Only in a build with -DTSGC_CENSUS (scripts/build_gc.py --census): what is dead, since when, and who refers to it (docs/GC-REFCOUNT.md).
//
// Nothing is ever freed. Every few MB ("a point"), and when the program says that a project was loaded or has ended, everything
// alive is marked, and each object that is not gets the number of that point. At the end, all objects and all references between
// them go to a file, for tools/gcrefcount/analyze.cpp. A dead object can no longer be written to, so its fields are still those with
// which it died.
//
//   TSGC_CENSUS_OUT      the file. Without it nothing happens
//   TSGC_CENSUS_MB       the distance of the points, 16 if not given
//   TSGC_CENSUS_AT       write the file at this point, and not when the process ends. With a high number: never. Then the run only prints
//                        its points, which is needed for programs that call GC.Collect (the end of a project of -b does)
//   TSGC_CENSUS_PHASES   which addresses belong to which part of the compiler (tools/gcrefcount/phases.py)
#pragma once
#include <stdint.h>

struct CensusHeader {
    char magic[8]; // "TSGCREF1"
    uint64_t types, points, objects, references;
    uint64_t base; // address of the program
};
struct CensusType { uint64_t address; uint32_t flags, baseSize; }; // address: relative to that of the program
enum CensusKind : uint32_t { CensusBudget, CensusLoaded, CensusProjectEnd, CensusExit };
struct CensusPoint { uint64_t allocated, liveObjects, liveBytes; uint32_t kind, roots; };
struct CensusObject {
    uint32_t size8; // in units of 8 bytes
    uint32_t references;
    uint16_t type;
    uint8_t birth; // allocated before this point, and after the one before it
    uint8_t death; // not alive at this point. 0: alive
    uint8_t phase, isRoot, hasFinalizer, large;
};
struct CensusReference { uint32_t to, offset; }; // number of the object, and which field

#ifdef TSGC_CENSUS
#include "heap.h"
void censusStart();
bool censusIsOn();
extern uint8_t censusKind; // of the next point
extern List<uint8_t> censusPhaseOfBlock;
void censusRun(uint8_t* start);
/// At a stop, before the tables are cleared.
void censusBefore(size_t blocks);
/// When everything alive is marked.
void censusAfter(size_t blocks, List<Object*>& roots, List<Object*>& finalizable);
#endif
