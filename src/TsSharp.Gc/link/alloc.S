// The fast path of allocation, linux-x64: take the memory from the thread's run, or from the next gap of the same block (tsgcNextGap, which never
// waits, so the runtime need not know that we are in it), or go to .NET's own helper, which asks the collector for a new run. Same as .NET's AllocFast.S, except that the thread's data is addressed directly (we are always
// linked into the executable, never into a library), so nothing has to be saved around a call.
// Linked with --wrap: __wrap_X is what compiled code calls as X, __real_X is .NET's.
//
// TSSHARP_NO_HEADERS: objects have no header, so each takes 8 bytes less than its type says (docs/GC-RUNTIME.md).
//
// Offsets in ee_alloc_context and MethodTable: AsmOffsets.h of the runtime. Heap::threadHeap checks where the first is.
#include "names.inc"

#define LIMIT qword ptr fs:[tls_CurrentThread@TPOFF]
#define NEXT qword ptr fs:[tls_CurrentThread@TPOFF + 8]
#define ELEMENT_SIZE 0
#define BASE_SIZE 4
#define LENGTH 8

#ifdef TSSHARP_NO_HEADERS
#define HEADER 8
#else
#define HEADER 0
#endif

.macro HELPER name
        .p2align 5
ENTRY __wrap_\name
        .cfi_startproc
.endm

.macro DONE name
2:      jmp     __real_\name
        .cfi_endproc
.endm

// rdi: MethodTable
HELPER RhpNewFast
        mov     ecx, [rdi + BASE_SIZE]
        mov     rax, NEXT
        lea     rcx, [rax + rcx - HEADER]
        cmp     rcx, LIMIT
        ja      1f
        mov     [rax], rdi              // The type comes first, as in .NET's: memory before NEXT can be walked.
        mov     NEXT, rcx
        ret
1:      push    rdi
        .cfi_adjust_cfa_offset 8
        mov     edi, [rdi + BASE_SIZE]
        sub     rdi, HEADER
        mov     rsi, fs:0
        lea     rsi, [rsi + tls_CurrentThread@TPOFF]
        call    NAME(tsgcNextGap)
        pop     rdi
        .cfi_adjust_cfa_offset -8
        test    rax, rax
        je      2f
        mov     [rax], rdi
        ret
DONE RhpNewFast

// rdi: MethodTable, rsi: length, rcx: size in bytes
.macro NEW_ARRAY
        mov     rax, NEXT
        add     rcx, rax
        cmp     rcx, LIMIT
        ja      1f
        mov     [rax], rdi
        mov     [rax + LENGTH], esi
        mov     NEXT, rcx
        ret
1:      sub     rcx, rax
        push    rdi
        push    rsi
        sub     rsp, 8
        .cfi_adjust_cfa_offset 24
        mov     rdi, rcx
        mov     rsi, fs:0
        lea     rsi, [rsi + tls_CurrentThread@TPOFF]
        call    NAME(tsgcNextGap)
        add     rsp, 8
        pop     rsi
        pop     rdi
        .cfi_adjust_cfa_offset -24
        test    rax, rax
        je      2f
        mov     [rax], rdi
        mov     [rax + LENGTH], esi
        ret
.endm

HELPER RhpNewPtrArrayFast
        cmp     rsi, 0x8000000
        jae     2f
        lea     rcx, [rsi * 8 + 24 - HEADER]
        NEW_ARRAY
DONE RhpNewPtrArrayFast

HELPER RhpNewArrayFast
        cmp     rsi, 0x7fffffff
        ja      2f
        movzx   ecx, word ptr [rdi + ELEMENT_SIZE]
        imul    rcx, rsi
        add     rcx, 24 + 7 - HEADER
        and     rcx, -8
        NEW_ARRAY
DONE RhpNewArrayFast

HELPER RhNewString
        cmp     rsi, 0x3FFFFFDF
        ja      2f
        lea     rcx, [rsi * 2 + 22 + 7 - HEADER]
        and     rcx, -8
        NEW_ARRAY
DONE RhNewString

// The address of what LIMIT and NEXT read, for the check.
ENTRY tsgcThreadData
        mov     rax, fs:0
        lea     rax, [rax + tls_CurrentThread@TPOFF]
        ret
