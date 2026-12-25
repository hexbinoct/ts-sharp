// Between epsilon.cpp and refcount.cpp.
#pragma once
#include <stddef.h>
#include <stdint.h>

struct RcTotals { uint64_t objects, zero, references, tooHigh, tooHighBy, tooLow, tooLowBy; };
void rcInitialize(uint8_t* start, size_t size);
/// A thread gets memory for new objects.
void rcChunk(uint8_t* start, size_t size);
void rcReport(const RcTotals& totals);
