; The fast path of allocation, win-x64: take the memory from the thread's run, or from the next gap of the same block (tsgcNextGap, which never
; waits, so the runtime need not know that we are in it), or go to .NET's own helper, which asks the collector for a new run. Same as ../link/alloc.S.
; What compiled code calls as X is __wrap_X here (EditObject.cs has changed the names), and X is .NET's.
;
; .NET's helper builds a frame from the registers and the return address that it finds. So it must be entered by a jump, as if we had never been there: that is
; why this is not written in C++. And each function that moves rsp needs its unwind data, and to end in one of the ways that Windows knows.
include runtime.inc

extern tsgcNextGap : proc
extern RhpNewFast : proc
extern RhpNewArrayFast : proc
extern RhpNewPtrArrayFast : proc
extern RhNewString : proc

        .code

; rcx: MethodTable
        align   16
__wrap_RhpNewFast proc
        THREAD_DATA rdx, edx, rax
        mov     r8d, [rcx + BASE_SIZE]
        mov     rax, [rdx + NEXT]
        lea     r8, [rax + r8 - HEADER]
        cmp     r8, [rdx + LIMIT]
        ja      newFromGap
        mov     [rax], rcx                      ; The type comes first, as in .NET's: memory before NEXT can be walked.
        mov     [rdx + NEXT], r8
        ret
__wrap_RhpNewFast endp

; rcx: MethodTable, rdx: the thread's data
newFromGap proc frame
        sub     rsp, 38h
        .allocstack 38h
        .endprolog
        mov     [rsp + 20h], rcx
        mov     ecx, [rcx + BASE_SIZE]
        sub     rcx, HEADER
        call    tsgcNextGap
        mov     rcx, [rsp + 20h]
        test    rax, rax
        je      none
        mov     [rax], rcx
        add     rsp, 38h
        ret
none:   add     rsp, 38h
        jmp     RhpNewFast
newFromGap endp

; rcx: MethodTable, rdx: length, r8: size in bytes. Tail: what to do when there is no room.
NEW_ARRAY macro tail
        THREAD_DATA r10, r10d, r9
        mov     rax, [r10 + NEXT]
        lea     r9, [rax + r8]
        cmp     r9, [r10 + LIMIT]
        ja      tail
        mov     [rax], rcx
        mov     [rax + LENGTH_], edx
        mov     [r10 + NEXT], r9
        ret
endm

; The same as newFromGap for arrays. r10: the thread's data
ARRAY_FROM_GAP macro name, helper
        local   none
name proc frame
        sub     rsp, 38h
        .allocstack 38h
        .endprolog
        mov     [rsp + 20h], rcx
        mov     [rsp + 28h], rdx
        mov     rcx, r8
        mov     rdx, r10
        call    tsgcNextGap
        mov     rcx, [rsp + 20h]
        mov     rdx, [rsp + 28h]
        test    rax, rax
        je      none
        mov     [rax], rcx
        mov     [rax + LENGTH_], edx
        add     rsp, 38h
        ret
none:   add     rsp, 38h
        jmp     helper
name endp
endm

        align   16
__wrap_RhpNewPtrArrayFast proc
        cmp     rdx, 8000000h
        jae     longPtrArray
        lea     r8, [rdx * 8 + 24 - HEADER]
        NEW_ARRAY ptrArrayFromGap
longPtrArray:
        jmp     RhpNewPtrArrayFast
__wrap_RhpNewPtrArrayFast endp

        align   16
__wrap_RhpNewArrayFast proc
        cmp     rdx, 7fffffffh
        ja      longArray
        movzx   r8d, word ptr [rcx + ELEMENT_SIZE]
        imul    r8, rdx
        add     r8, 24 + 7 - HEADER
        and     r8, -8
        NEW_ARRAY arrayFromGap
longArray:
        jmp     RhpNewArrayFast
__wrap_RhpNewArrayFast endp

        align   16
__wrap_RhNewString proc
        cmp     rdx, 3FFFFFDFh
        ja      longString
        lea     r8, [rdx * 2 + 22 + 7 - HEADER]
        and     r8, -8
        NEW_ARRAY stringFromGap
longString:
        jmp     RhNewString
__wrap_RhNewString endp

ARRAY_FROM_GAP ptrArrayFromGap, RhpNewPtrArrayFast
ARRAY_FROM_GAP arrayFromGap, RhpNewArrayFast
ARRAY_FROM_GAP stringFromGap, RhNewString

        end
