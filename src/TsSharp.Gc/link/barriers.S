// Write barriers for a collector without generations: a store and nothing else. This file defines every symbol of .NET's
// WriteBarriers.S, so the linker takes these and leaves out that object file of libRuntime.
// The compiled code calls them with the address in rdi and the reference in rsi; only r10, r11 and rdi may change.
// If the store goes to null, EHHelpers.cpp expects the fault at the ...AVLocation labels.
#include "names.inc"

        .p2align 4
ENTRY RhpAssignRef
ENTRY RhpAssignRefESI
ENTRY RhpAssignRefAVLocation
        mov     [rdi], rsi
        ret

        .p2align 4
ENTRY RhpCheckedAssignRef
ENTRY RhpCheckedAssignRefESI
ENTRY RhpCheckedAssignRefAVLocation
        mov     [rdi], rsi
        ret

        .p2align 4
ENTRY RhpCheckedLockCmpXchg
        mov     rax, rdx
        lock cmpxchg [rdi], rsi
        ret

        .p2align 4
ENTRY RhpCheckedXchg
        mov     rax, rsi
        xchg    [rdi], rax
        ret
