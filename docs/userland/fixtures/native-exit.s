// Linux x64 ABI: bounded argv[1] decimal status, exit(2) syscall number 60.
.intel_syntax noprefix
.text
.global _start
_start:
    mov rsi, [rsp+16]
    xor edi, edi
    xor ecx, ecx
.Lnext:
    movzx edx, byte ptr [rsi+rcx]
    test edx, edx
    jz .Lfinish
    cmp ecx, 3
    jae .Linvalid
    sub edx, 48
    cmp edx, 9
    ja .Linvalid
    imul edi, edi, 10
    add edi, edx
    cmp edi, 255
    ja .Linvalid
    inc ecx
    jmp .Lnext
.Lfinish:
    test ecx, ecx
    jz .Linvalid
    jmp .Lexit
.Linvalid:
    mov edi, 255
.Lexit:
    mov eax, 60
    syscall
    ud2
