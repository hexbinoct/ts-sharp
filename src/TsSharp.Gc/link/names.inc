// For the assembly files in this folder.
.intel_syntax noprefix
#ifdef __APPLE__
#define NAME(x) _##x
#define HIDDEN(x) .private_extern NAME(x)
#else
#define NAME(x) x
#define HIDDEN(x) .hidden NAME(x)
        .section .note.GNU-stack, "", @progbits
#endif
        .text
.macro ENTRY name
        .globl NAME(\name)
        HIDDEN(\name)
NAME(\name):
.endm
