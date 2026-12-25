// Between epsilon.cpp and refcount.cpp.
#pragma once
#include <stddef.h>
#include <stdint.h>

struct RcTotals { uint64_t objects, zero, references, tooHigh, tooHighBy, tooLow, tooLowBy, bytes, zeroBytes, neverStored, neverStoredBytes; };
void rcInitialize(uint8_t* start, size_t size);
/// A thread gets memory for new objects.
void rcChunk(uint8_t* start, size_t size);
/// Whether a reference to the object was ever stored into the heap, through a barrier (only with RC=6).
bool rcWasStored(const void* object);
void rcReport(const RcTotals& totals);
