# BSD-3-Clause. Independently assembled/linkable x86-64 ELF test application.
# Current Gen3 can prepare this image from disk but must not execute it yet.
.intel_syntax noprefix
.global _start
.text
_start:
    mov eax, 1
    mov edi, 1
    lea rsi, [rip + message]
    mov edx, message_end - message
    syscall
    cmp rax, message_end - message
    jne failed
    xor edi, edi
    jmp finished
failed:
    mov edi, 1
finished:
    mov eax, 60
    syscall
    ud2
.section .rodata
message:
    .ascii "Hello from an independent ELF!\n"
message_end:
.section .note.GNU-stack,"",@progbits
