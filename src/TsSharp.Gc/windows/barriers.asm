; Write barriers, win-x64. Same as ../link/barriers.S. This file defines every symbol of .NET's WriteBarriers.asm, so the linker takes these and leaves out
; that object file of the runtime's library. The compiled code calls them with the address in rcx and the reference in rdx; only rcx, r10 and r11 may change.
; If the store goes to null, EHHelpers.cpp expects the fault at the ...AVLocation labels, and nothing but the return address on the stack.
;
; As long as every collection looks at the whole heap, the store is all there is to do, and compiled code does it itself: the calls were
; replaced when the program was built (EditObject.cs). A large heap makes it worth to look only at what is new. Then the collector sets
; tsgcCards, and turns the stores into calls again (patch.cpp).
include runtime.inc

public tsgcCards, tsgcBundles, tsgcHeapStart, tsgcUsed
        .data?
tsgcCards       dq ?            ; Indexed with address >> 9. Null: nobody wants to know
tsgcBundles     dq ?            ; address >> 21
tsgcHeapStart   dq ?
tsgcUsed        dq ?            ; Heap::used

        .code

; Sets the card of the address in rcx, if a reference was stored there, and it is in an object that was already there at the last collection. New
; objects will be looked at anyway, and most stores go to them. Two questions find them: is it in the thread's current run, and does the
; map of used memory (Heap::used, one bit for 16 bytes) not have it? The heap is 2^38 bytes for small objects, then 2^38 for large ones.
SET_CARD macro
        local   done, notInRun, mark, isLarge
        mov     r10, tsgcCards
        test    r10, r10
        je      done
        test    rdx, rdx
        je      done
        THREAD_DATA r10, r10d, r11
        cmp     rcx, [r10 + RUN_START]
        jb      notInRun
        cmp     rcx, [r10 + LIMIT]
        jb      done
notInRun:
        mov     r11, rcx
        sub     r11, tsgcHeapStart
        mov     r10, r11
        shr     r10, 38
        jne     isLarge
        mov     r10, r11
        shr     r10, 7
        add     r10, tsgcUsed
        movzx   r10d, byte ptr [r10]
        shr     r11d, 4
        and     r11d, 7
        bt      r10d, r11d
        jnc     done
mark:   mov     r10, tsgcCards
        shr     rcx, 9
        cmp     byte ptr [rcx + r10], 0
        jne     done
        mov     byte ptr [rcx + r10], 1
        shr     rcx, 12
        add     rcx, tsgcBundles
        cmp     byte ptr [rcx], 0
        jne     done
        mov     byte ptr [rcx], 1
done:   ret
isLarge:cmp     r10, 1
        je      mark
        ret
endm

ALSO macro name
name label proc
        public  name
endm

        align   16
RhpAssignRef proc
        ALSO    RhpAssignRefEDX
        ALSO    RhpAssignRefAVLocation
        ALSO    RhpCheckedAssignRef
        ALSO    RhpCheckedAssignRefEDX
        ALSO    RhpCheckedAssignRefAVLocation
        mov     [rcx], rdx
        SET_CARD
RhpAssignRef endp

; rcx: address, rdx: new value, r8: the one that it must have now
        align   16
RhpCheckedLockCmpXchg proc
        mov     rax, r8
        lock cmpxchg [rcx], rdx
        jne     notStored
        SET_CARD
notStored:
        ret
RhpCheckedLockCmpXchg endp

        align   16
RhpCheckedXchg proc
        mov     rax, rdx
        xchg    [rcx], rax
        SET_CARD
RhpCheckedXchg endp

        end
