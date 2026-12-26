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
}

/// All threads are stopped, and none is at one of these instructions: they stop at calls and where the compiler has put a check. Returns false
/// if the system does not allow to change code; then nothing has changed.
bool switchBarriersOn(uint8_t* cards, uint8_t* bundles, uint8_t* heapStart, uint8_t* used) {
    uint8_t* from = __start___managedcode;
    uint8_t* to = __stop___managedcode;
    auto page = (uint8_t*)((uintptr_t)from & ~(uintptr_t)4095);
    size_t size = ((size_t)(to - page) + 4095) & ~(size_t)4095;
    if (syscall(SYS_membarrier, MEMBARRIER_CMD_REGISTER_PRIVATE_EXPEDITED_SYNC_CORE, 0, 0) != 0) return false;
    if (mprotect(page, size, PROT_READ | PROT_WRITE | PROT_EXEC) != 0) return false;
    tsgcBundles = bundles;
    tsgcHeapStart = heapStart;
    tsgcUsed = used;
    tsgcCards = cards;
    for (uint8_t* p = from; p + 5 <= to && (p = (uint8_t*)memchr(p, 0x3E, to - p - 4)); p++) {
        if (p[1] != 0x48 || p[2] != 0x89) continue;
        uint8_t call;
        if (p[3] == 0x77 && p[4] == 0x00) call = 0xE8;      // mov ds:[rdi + 0], rsi
        else if (p[3] == 0x37 && p[4] == 0xC3) call = 0xE9; // mov ds:[rdi], rsi; ret
        else continue;
#ifdef TSGC_FAULT_EVERY // To see that the checks find a store that was forgotten.
        static int s_count;
        if (++s_count % TSGC_FAULT_EVERY == 0) continue;
#endif
        auto distance = (int32_t)((uint8_t*)RhpAssignRef - (p + 5));
        *p = call;
        memcpy(p + 1, &distance, 4);
        p += 4;
    }
    mprotect(page, size, PROT_READ | PROT_EXEC);
    // Every processor that runs one of our threads must forget what it has read ahead of the old code.
    syscall(SYS_membarrier, MEMBARRIER_CMD_PRIVATE_EXPEDITED_SYNC_CORE, 0, 0);
    return true;
}
