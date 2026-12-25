// Write barriers that count references, for measurements (docs/GC-REFCOUNT.md). In place of barriers.S, together with refcount.cpp.
//   RC=1  a call that only stores: what the call costs
//   RC=2  counts in the 4 unused bytes before each object, not atomic: wrong as soon as two threads count the same object
//   RC=3  the same with atomic operations
//   RC=7  counts atomically, but not the store: right as long as no two threads store into the same field at the same time
//   RC=4  "coalescing": one bit for each field says whether its old value has to be written down before the first change since the
//         last collection. Here nothing is ever old, so this measures the question, not the answer
//   RC=5  writes old and new reference to a buffer of the thread, for somebody else to count
//   RC=8  which objects are never stored into the heap, and who allocates them: see refcount.cpp. The barrier sets a bit for the
//         object that is stored; allocation is followed by a call
//   RC=6  statistics, see refcount.cpp. Slow
// Only r10, r11 and rdi may change. The first access to [rdi] has to be at the ...AVLocation label (EHHelpers.cpp).
#include "names.inc"

#define HEAP qword ptr [rip + NAME(rcHeapStart)]
#define COUNT(object) dword ptr [object - 8]

#if RC == 2
#define LOCK
#else
#define LOCK lock
#endif

/// r10: the old reference, rsi: the new one. Objects are in our heap, or part of the program, which is at lower addresses; or null.
.macro COUNT_BOTH
        cmp     rsi, HEAP
        jb      1f
        LOCK inc COUNT(rsi)
1:      cmp     r10, HEAP
        jb      2f
        LOCK dec COUNT(r10)
        je      3f
2:      ret
3:      // Nothing in the heap refers to it any more: a candidate, unless a stack does. Remembered in a buffer of 1,024 (never read).
        mov     r11, qword ptr fs:[rcBuffer@TPOFF]
        test    r11, r11
        jz      2b
        mov     edi, dword ptr fs:[rcNext@TPOFF]
        and     edi, 1023
        mov     [r11 + rdi * 8], r10
        inc     dword ptr fs:[rcNext@TPOFF]
        ret
.endm

/// rsi: an object that is now in the heap
.macro SET_STORED
        cmp     rsi, HEAP
        jb      2f
        mov     r11, rsi
        sub     r11, HEAP
        shr     r11, 3
        mov     r10, [rip + NAME(rcBits)]
        bt      [r10], r11
        jc      2f
        lock bts [r10], r11
2:      ret
.endm

.macro BARRIER name, checked
        .p2align 5
ENTRY \name
ENTRY \name\()ESI
#if RC == 1
ENTRY \name\()AVLocation
        mov     [rdi], rsi
        ret
#elif RC == 2 || RC == 3 || RC == 7
#if RC != 3
ENTRY \name\()AVLocation
        mov     r10, [rdi]
        mov     [rdi], rsi
#else
        mov     r10, rsi
ENTRY \name\()AVLocation
        xchg    [rdi], r10
#endif
    .if \checked
        cmp     rdi, HEAP
        jb      2f
        mov     r11, HEAP
        add     r11, [rip + NAME(rcHeapSize)]
        cmp     rdi, r11
        jae     2f
    .endif
        COUNT_BOTH
#elif RC == 4
ENTRY \name\()AVLocation
        mov     r10, [rdi]
        mov     r11, rdi
        sub     r11, HEAP
    .if \checked
        cmp     r11, [rip + NAME(rcHeapSize)]
        jae     2f
    .endif
        shr     r11, 9
        shl     r11, 3
        add     r11, [rip + NAME(rcBits)]
        mov     r11, [r11]
        // bit number: (rdi >> 3) & 63
        push    rcx
        mov     ecx, edi
        shr     ecx, 3
        bt      r11, rcx
        pop     rcx
        jc      3f
2:      mov     [rdi], rsi
        ret
3:      ud2     // never here: would write down rdi and r10
#elif RC == 5
ENTRY \name\()AVLocation
        mov     r10, [rdi]
        mov     [rdi], rsi
    .if \checked
        sub     rdi, HEAP
        cmp     rdi, [rip + NAME(rcHeapSize)]
        jae     2f
    .endif
        mov     r11, qword ptr fs:[rcBuffer@TPOFF]
        test    r11, r11
        jz      2f
        mov     edi, dword ptr fs:[rcNext@TPOFF]
        and     edi, (1 << 16) - 1      // 1 MB, which others would have to empty
        shl     rdi, 4
        mov     [r11 + rdi], r10
        mov     [r11 + rdi + 8], rsi
        inc     dword ptr fs:[rcNext@TPOFF]
2:      ret
#elif RC == 8
ENTRY \name\()AVLocation
        mov     [rdi], rsi
    .if \checked
        sub     rdi, HEAP
        cmp     rdi, [rip + NAME(rcHeapSize)]
        jae     2f
    .endif
        SET_STORED
#elif RC == 6
ENTRY \name\()AVLocation
        mov     r10, [rdi]
        SAVE
        mov     edx, \checked
        call    NAME(rcStore)
        RESTORE
        ret
#endif
.endm

.macro SAVE
        push    rax
        push    rcx
        push    rdx
        push    rsi
        push    rdi
        push    r8
        push    r9
        push    rbp
        mov     rbp, rsp
        sub     rsp, 512
        and     rsp, -16
        fxsave  [rsp]           // refcount.cpp is compiled without AVX, so the upper halves stay as they are
.endm
.macro RESTORE
        fxrstor [rsp]
        mov     rsp, rbp
        pop     rbp
        pop     r9
        pop     r8
        pop     rdi
        pop     rsi
        pop     rdx
        pop     rcx
        pop     rax
.endm

        BARRIER RhpAssignRef, 0
        BARRIER RhpCheckedAssignRef, 1

        .p2align 4
ENTRY RhpCheckedLockCmpXchg
        mov     rax, rdx
        lock cmpxchg [rdi], rsi
#if RC == 6 || RC == 2 || RC == 3 || RC == 7
        jne     2f
        mov     r10, rax
#if RC == 6
        SAVE
        mov     rdx, r10
        call    NAME(rcExchange)
        RESTORE
        ret
#else
        COUNT_BOTH
#endif
#endif
#if RC == 8
        jne     2f
        SET_STORED
#endif
2:      ret

        .p2align 4
ENTRY RhpCheckedXchg
        mov     rax, rsi
        xchg    [rdi], rax
#if RC == 8
        SET_STORED
#endif
#if RC == 6 || RC == 2 || RC == 3 || RC == 7
        mov     r10, rax
#if RC == 6
        SAVE
        mov     rdx, r10
        call    NAME(rcExchange)
        RESTORE
        ret
#else
        COUNT_BOTH
#endif
#endif
2:      ret

#if RC == 8
// Allocation, with a note about who asked. alloc.S is compiled with RC=8, too, and calls its functions fast_X then.
.macro ALLOCATE name
        .p2align 4
ENTRY __wrap_\name
        push    rbp
        mov     rbp, rsp
        call    NAME(fast_\name)
        mov     rdi, rax
        mov     rsi, rbp
        call    NAME(rcAllocated)
        pop     rbp
        ret
.endm
        ALLOCATE RhpNewFast
        ALLOCATE RhpNewPtrArrayFast
        ALLOCATE RhpNewArrayFast
        ALLOCATE RhNewString
#endif
