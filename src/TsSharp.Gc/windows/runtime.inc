; For the assembler files in this folder: what they know about .NET's runtime (AsmOffsets.h, AsmMacros.inc there). Heap::threadHeap checks the first part.

; ee_alloc_context, with which the runtime's data of a thread begins
LIMIT           equ 0           ; the end of the thread's run, or a little before it if allocations are sampled
NEXT            equ 8           ; gc_alloc_context::alloc_ptr
RUN_START       equ 48          ; gc_alloc_context::gc_reserved_2
; MethodTable
ELEMENT_SIZE    equ 0
BASE_SIZE       equ 4
; arrays and strings
LENGTH_         equ 8

ifdef TSSHARP_NO_HEADERS
HEADER          equ 8           ; An object takes so much less than its type says.
else
HEADER          equ 0
endif

extern _tls_index : dword
extern tls_CurrentThread : dword

; dest: a register for the address of the runtime's data of this thread. dest32: the lower half of it.
THREAD_DATA macro dest, dest32, other
        mov     dest32, [_tls_index]
        mov     other, gs:[58h]                 ; TEB::ThreadLocalStoragePointer
        mov     other, [other + dest * 8]
        mov     dest32, SECTIONREL tls_CurrentThread
        add     dest, other
endm
