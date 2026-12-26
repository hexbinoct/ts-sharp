// Copies references. It is recorded for the collector only if barriers were switched on, see barriers.S.
//
// The other way to make .NET's version skip that would be to announce an empty heap (g_lowest_address = g_highest_address). Do not:
// the runtime also ignores every guess outside of that range when it searches parts of the stack (GcEnum.cpp), so objects in
// use would be freed.
#include <stddef.h>
#include <stdint.h>
#ifdef _WIN32
#include "../windows/msvc.h"
#endif

extern "C" {
extern uint8_t* tsgcCards __attribute__((visibility("hidden")));
extern uint8_t* tsgcBundles __attribute__((visibility("hidden")));
extern uint8_t* tsgcHeapStart __attribute__((visibility("hidden")));
extern uint8_t* tsgcUsed __attribute__((visibility("hidden")));
}

static void setCards(uintptr_t from, uintptr_t to) {
    uintptr_t offset = from - (uintptr_t)tsgcHeapStart;
    if (from == to || offset >> 39) return;
    if (!(offset >> 38) && !(tsgcUsed[offset >> 7] >> ((offset >> 4) & 7) & 1)) return; // a new object
    for (uintptr_t card = from >> 9; card <= (to - 1) >> 9; card++) {
        if (!tsgcCards[card]) tsgcCards[card] = 1;
    }
    for (uintptr_t bundle = from >> 21; bundle <= (to - 1) >> 21; bundle++) {
        if (!tsgcBundles[bundle]) tsgcBundles[bundle] = 1;
    }
}

/// Linked with --wrap. Whole words, since other threads may read them meanwhile. The areas may overlap.
extern "C" void __wrap_RhBulkMoveWithWriteBarrier(size_t* to, const size_t* from, size_t bytes) {
    size_t count = bytes / sizeof(size_t);
    if (__builtin_expect(tsgcCards != nullptr, 0)) setCards((uintptr_t)to, (uintptr_t)to + bytes);
#if !defined(__x86_64__) && !defined(_M_X64)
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
