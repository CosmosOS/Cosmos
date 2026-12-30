// Fixed CPL3 fault-only fixture: UD2, privileged HLT, or read from stack guard.
.intel_syntax noprefix
.text
.global _start
_start:
    mov rsi, [rsp+16]
    cmp byte ptr [rsi], 'u'
    je fault_ud
    cmp byte ptr [rsi], 'g'
    je fault_gp
    mov rax, rsp
    and rax, -4096
    sub rax, 8192
fault_pf:
    mov al, [rax]
    ud2
fault_ud:
    ud2
fault_gp:
    hlt
    ud2
