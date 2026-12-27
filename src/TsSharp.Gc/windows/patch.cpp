// Switches the write barriers on while the program runs. Same as ../link/patch.cpp, where the reasons are.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <stdint.h>
#include <string.h>

void* __cdecl __managedcode_a(); // The first and the last function between which the linker puts all compiled code (Bootstrap/main.cpp of the runtime).
void* __cdecl __managedcode_z();

extern "C" {
void RhpAssignRef();
extern uint8_t* tsgcCards;
extern uint8_t* tsgcBundles;
extern uint8_t* tsgcHeapStart;
extern uint8_t* tsgcUsed;
extern const int tsgcInlinedStores; // counted by the build
}

/// Calls visit(place) for each store that the build has put in the place of a call: mov ds:[rcx + 0], rdx.
template <typename Visit> static void forEachStore(uint8_t* from, uint8_t* to, Visit visit) {
    for (uint8_t* p = from; p + 5 <= to && (p = (uint8_t*)memchr(p, 0x3E, to - p - 4)); p++) {
        if (p[1] == 0x48 && p[2] == 0x89 && p[3] == 0x51 && p[4] == 0x00) visit(p);
    }
}

/// All threads that run compiled code are stopped, but others may be in functions of the runtime, which are on the same pages: so these stay executable.
/// (What is written becomes a copy of this process, as with any other change of a program in memory.) Returns false if the system does not allow
/// it (a "dynamic code policy" of the process), or if not all stores are there; then nothing has changed.
bool switchBarriersOn(uint8_t* cards, uint8_t* bundles, uint8_t* heapStart, uint8_t* used) {
    auto from = (uint8_t*)__managedcode_a, to = (uint8_t*)__managedcode_z;
    // First only count. A debugger or a tracer can have put a breakpoint over one of these places. It would stay a plain store when that is gone.
    int count = 0;
    forEachStore(from, to, [&](uint8_t*) { count++; });
    if (count != tsgcInlinedStores) return false;
    DWORD before;
    if (!VirtualProtect(from, to - from, PAGE_EXECUTE_READWRITE, &before)) return false;
    tsgcBundles = bundles;
    tsgcHeapStart = heapStart;
    tsgcUsed = used;
    tsgcCards = cards;
    count = 0;
    forEachStore(from, to, [&](uint8_t* p) {
#ifdef TSGC_FAULT_EVERY // To see that the checks find a store that was forgotten.
        if (++count % TSGC_FAULT_EVERY == 0) return;
#endif
        auto distance = (int32_t)((uint8_t*)RhpAssignRef - (p + 5));
        *p = 0xE8; // call
        memcpy(p + 1, &distance, 4);
    });
    VirtualProtect(from, to - from, before, &before); // If this fails, the code stays writable. It is right nevertheless.
    // Every processor that runs one of our threads must forget what it has read ahead of the old code.
    FlushInstructionCache(GetCurrentProcess(), from, to - from);
    FlushProcessWriteBuffers();
    return true;
}
