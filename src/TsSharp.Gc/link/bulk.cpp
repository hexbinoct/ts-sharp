// Copies references without recording it for the collector, for one without generations. See barriers.S for single ones.
//
// The other way to make .NET's version skip that would be to announce an empty heap (g_lowest_address = g_highest_address). Do not:
// the runtime also ignores every guess outside of that range when it searches parts of the stack (GcEnum.cpp), so objects in
// use would be freed.
#include <stddef.h>

/// Linked with --wrap. Whole words, since other threads may read them meanwhile. The areas may overlap.
extern "C" void __wrap_RhBulkMoveWithWriteBarrier(size_t* to, const size_t* from, size_t bytes) {
    size_t count = bytes / sizeof(size_t);
#ifndef __x86_64__
    __atomic_thread_fence(__ATOMIC_SEQ_CST); // Who sees the references must also see what is in the objects.
#endif
    if (to <= from || from + count <= to) {
        for (; count >= 4; count -= 4, to += 4, from += 4) {
            size_t a = from[0], b = from[1], c = from[2], d = from[3];
            to[0] = a, to[1] = b, to[2] = c, to[3] = d;
        }
        for (; count; count--) *(volatile size_t*)to++ = *from++; // volatile: not to become a call of memcpy, which may copy bytes
    } else {
        for (; count >= 4; count -= 4) {
            size_t a = from[count - 4], b = from[count - 3], c = from[count - 2], d = from[count - 1];
            to[count - 4] = a, to[count - 3] = b, to[count - 2] = c, to[count - 1] = d;
        }
        for (; count; count--) ((volatile size_t*)to)[count - 1] = from[count - 1];
    }
}
