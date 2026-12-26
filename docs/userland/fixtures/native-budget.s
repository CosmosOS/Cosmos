// Fixed deliberately nonterminating CPL3 loop. The kernel counts hardware #DB traps.
.intel_syntax noprefix
.text
.global _start
_start:
    inc r12
    jmp _start
    ud2
    nop
