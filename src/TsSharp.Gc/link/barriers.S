// Write barriers. This file defines every symbol of .NET's WriteBarriers.S, so the linker takes these and leaves out that object file of
// libRuntime. The compiled code calls them with the address in rdi and the reference in rsi; only r10, r11 and rdi may change.
// If the store goes to null, EHHelpers.cpp expects the fault at the ...AVLocation labels.
//
// As long as every collection looks at the whole heap, the store is all there is to do, and compiled code does it itself: the calls were
// replaced when the program was built (TsSharp.Gc.targets). A large heap makes it worth to look only at what is new. Then the collector sets
// tsgcCards, and turns the stores into calls again (patch.cpp).
#include "names.inc"

        .bss
        .p2align 3
.macro VARIABLE name
        .globl NAME(\name)
        HIDDEN(\name)
NAME(\name): .zero 8
.endm
VARIABLE tsgcCards      // Indexed with address >> 9. Null: nobody wants to know
VARIABLE tsgcBundles    // address >> 21
VARIABLE tsgcHeapStart
        .text

#define RUN_END fs:[tls_CurrentThread@TPOFF]
#define RUN_START fs:[tls_CurrentThread@TPOFF + 48] // gc_alloc_context::gc_reserved_2

// Sets the card of the address in rdi, if a reference to an object was stored there, and the address is in the heap (2^39 bytes).
// What is in the thread's current run is new, and will be looked at anyway. That is where most stores go.
.macro SET_CARD
        mov     r10, [rip + NAME(tsgcCards)]
        test    r10, r10
        je      1f
        test    rsi, rsi
        je      1f
        cmp     rdi, RUN_START
        jb      2f
        cmp     rdi, RUN_END
        jb      1f
2:      mov     r11, rdi
        sub     r11, [rip + NAME(tsgcHeapStart)]
        shr     r11, 39
        jne     1f
        shr     rdi, 9
        cmp     byte ptr [rdi + r10], 0
        jne     1f
        mov     byte ptr [rdi + r10], 1
        shr     rdi, 12
        add     rdi, [rip + NAME(tsgcBundles)]
        cmp     byte ptr [rdi], 0
        jne     1f
        mov     byte ptr [rdi], 1
1:      ret
.endm

        .p2align 5
ENTRY RhpAssignRef
ENTRY RhpAssignRefESI
ENTRY RhpAssignRefAVLocation
ENTRY RhpCheckedAssignRef
ENTRY RhpCheckedAssignRefESI
ENTRY RhpCheckedAssignRefAVLocation
        mov     [rdi], rsi
        SET_CARD

        .p2align 4
ENTRY RhpCheckedLockCmpXchg
        mov     rax, rdx
        lock cmpxchg [rdi], rsi
        jne     1f
        SET_CARD

        .p2align 4
ENTRY RhpCheckedXchg
        mov     rax, rsi
        xchg    [rdi], rax
        SET_CARD
