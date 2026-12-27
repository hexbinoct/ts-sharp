// Switches the write barriers on while the program runs.
//
// Between collections, references that are stored into old objects matter only if the next collection does not look at old objects. That
// pays for heaps of some size, and costs all programs a few percent of their time if it is decided when they are built. So the build leaves plain
// stores in the code, of a form that no compiler writes: with a prefix that has no effect, they are as long as a call. Here they become calls.
#include "../os.h"
#include <linux/membarrier.h>

extern "C" {
extern uint8_t __start___managedcode[] __attribute__((visibility("hidden")));
extern uint8_t __stop___managedcode[] __attribute__((visibility("hidden")));
void RhpAssignRef();
extern uint8_t* tsgcCards;
extern uint8_t* tsgcBundles;
extern uint8_t* tsgcHeapStart;
extern uint8_t* tsgcUsed;
extern const int tsgcInlinedStores __attribute__((visibility("hidden"))); // counted by the build
}

/// Calls visit(place) for each store that the build has put in the place of a call: mov ds:[rdi + 0], rsi.
template <typename Visit> static void forEachStore(uint8_t* from, uint8_t* to, Visit visit) {
    for (uint8_t* p = from; p + 5 <= to && (p = (uint8_t*)memchr(p, 0x3E, to - p - 4)); p++) {
        if (p[1] == 0x48 && p[2] == 0x89 && p[3] == 0x77 && p[4] == 0x00) visit(p);
    }
}

/// Tells the system which kind of membarrier will be wanted. Before main, when the process has one thread: with a second one (the runtime starts one before it
/// asks for a collector) this takes 12 to 16 ms, since every processor has to pass through the scheduler.
__attribute__((constructor)) static void prepareForSwitch() { syscall(SYS_membarrier, MEMBARRIER_CMD_REGISTER_PRIVATE_EXPEDITED_SYNC_CORE, 0, 0); }

/// All threads are stopped. One can stand right before such a store. Then it goes on with the call, which does the same and more: both have 5 bytes, so
/// no thread can stand in the middle, and the compiler has already treated the place as a call (which registers survive, and what is alive). Returns false
/// if the system does not allow to change code, or if not all stores are there; then nothing has changed.
bool switchBarriersOn(uint8_t* cards, uint8_t* bundles, uint8_t* heapStart, uint8_t* used) {
    uint8_t* from = __start___managedcode;
    uint8_t* to = __stop___managedcode;
    auto page = (uint8_t*)((uintptr_t)from & ~(uintptr_t)4095);
    size_t size = ((size_t)(to - page) + 4095) & ~(size_t)4095;
    if (syscall(SYS_membarrier, MEMBARRIER_CMD_REGISTER_PRIVATE_EXPEDITED_SYNC_CORE, 0, 0) != 0) return false;
    if (mprotect(page, size, PROT_READ | PROT_WRITE | PROT_EXEC) != 0) return false;
    // First only count. A debugger or a tracer can have put a breakpoint over one of these places. It would stay a plain store when that is gone.
    int count = 0;
    forEachStore(from, to, [&](uint8_t*) { count++; });
    if (count != tsgcInlinedStores) {
        mprotect(page, size, PROT_READ | PROT_EXEC);
        return false;
    }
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
    mprotect(page, size, PROT_READ | PROT_EXEC); // If this fails, the code stays writable. It is right nevertheless.
    // Every processor that runs one of our threads must forget what it has read ahead of the old code.
    syscall(SYS_membarrier, MEMBARRIER_CMD_PRIVATE_EXPEDITED_SYNC_CORE, 0, 0);
    return true;
}
