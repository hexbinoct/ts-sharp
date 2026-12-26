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
VARIABLE tsgcUsed       // Heap::used
        .text

#define RUN_END fs:[tls_CurrentThread@TPOFF]
#define RUN_START fs:[tls_CurrentThread@TPOFF + 48] // gc_alloc_context::gc_reserved_2

// Sets the card of the address in rdi, if a reference was stored there, and it is in an object that was already there at the last collection. New
// objects will be looked at anyway, and most stores go to them. Two questions find them: is it in the thread's current run, and does the
// map of used memory (Heap::used, one bit for 16 bytes) not have it? The heap is 2^38 bytes for small objects, then 2^38 for large ones.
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
        mov     r10, r11
        shr     r10, 38
        jne     3f
        mov     r10, r11
        shr     r10, 7
        add     r10, [rip + NAME(tsgcUsed)]
        movzx   r10d, byte ptr [r10]
        shr     r11d, 4
        and     r11d, 7
        bt      r10d, r11d
        jnc     1f
4:      mov     r10, [rip + NAME(tsgcCards)]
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
3:      cmp     r10, 1
        je      4b
        ret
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
