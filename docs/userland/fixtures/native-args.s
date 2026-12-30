// BSD-3-Clause. Static argv reader; exact encoded bytes in Gen3StaticElfImage.
.intel_syntax noprefix
.text
.global _start
_start:
    mov r12,[rsp]
    mov r13d,1
.Lnext:
    mov rsi,[rsp+r13*8+8]
    xor edx,edx
.Lscan:
    cmp edx,512
    jae .Lwrite
    cmp byte ptr [rsi+rdx],0
    je .Lwrite
    inc edx
    jmp .Lscan
.Lwrite:
    mov eax,1
    mov edi,1
    syscall
    cmp rax,rdx
    jne .Lfail
    lea rsi,[rip+.Lnewline]
    mov edx,1
    mov eax,1
    mov edi,1
    syscall
    cmp rax,rdx
    jne .Lfail
    inc r13
    cmp r13,r12
    jb .Lnext
    xor edi,edi
    jmp .Lexit
.Lfail:
    mov edi,1
.Lexit:
    mov eax,60
    syscall
    ud2
.Lnewline:
    .byte 10
