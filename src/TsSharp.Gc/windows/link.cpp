// What only a collector that is linked into the program needs to know about the runtime.
#include <stdint.h>

// The runtime's data of this thread. In thread.cpp it is a variable of another type, but only its name and address count.
extern "C" {
extern __declspec(thread) char tls_CurrentThread[];
}

/// Heap::threadHeap compares this with what the runtime hands to the collector, because the assembler files of this folder rely on it.
extern "C" uint8_t* tsgcThreadData() { return (uint8_t*)tls_CurrentThread; }
