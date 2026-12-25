// Between epsilon.cpp and refcount.cpp.
#pragma once
#include <stddef.h>
#include <stdint.h>

struct RcTotals { uint64_t objects, zero, references, tooHigh, tooHighBy, tooLow, tooLowBy, bytes, zeroBytes, neverStored, neverStoredBytes; };
void rcInitialize(uint8_t* start, size_t size);
/// A thread gets memory for new objects.
void rcChunk(uint8_t* start, size_t size);
/// Whether a reference to the object was ever stored into the heap, through a barrier (only with RC=6 and 8).
bool rcWasStored(const void* object);
void rcReport(const RcTotals& totals);
/// Calls visit for each object that there is. In epsilon.cpp.
void rcVisitObjects(void (*visit)(const void* object, size_t bytes));
/// RC=8: adds an object to the numbers of the place where it was allocated.
void rcCountSite(const void* object, size_t bytes);
