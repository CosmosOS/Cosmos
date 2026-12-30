// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
// Standalone source for the embedded fixed diagnostic; not linked into the kernel.
.intel_syntax noprefix
.text
.global start
start:
    mov eax, 1
    mov edi, 1
    lea rsi, [rip + message]
    mov edx, 7
    syscall
    cmp rax, 7
    jne fail
    mov eax, 1
    mov edi, 99
    mov edx, 1
    syscall
    cmp rax, -9
    jne fail
    mov eax, 1
    mov edi, 1
    xor esi, esi
    syscall
    cmp rax, -14
    jne fail
    mov eax, 1
    xor edx, edx
    syscall
    test rax, rax
    jne fail
    mov eax, 1
    lea rsi, [rip + message_end - 1]
    mov edx, 2
    syscall
    cmp rax, -14
    jne fail
    // Derive the boundary between the two admitted stack pages without
    // changing RSP. Reject pointers straddling the guard or the upper end.
    mov r12, rsp
    and r12, -4096
    mov eax, 1
    lea rsi, [r12 - 4097]
    mov edx, 2
    syscall
    cmp rax, -14
    jne fail
    mov eax, 1
    lea rsi, [r12 + 4095]
    mov edx, 2
    syscall
    cmp rax, -14
    jne fail
    // read(0, user buffer, count): fixed kernel-owned input stream.
    // Reject RX destinations, unowned memory and invalid fd first.
    xor eax, eax
    xor edi, edi
    lea rsi, [rip + message]
    mov edx, 1
    syscall
    cmp rax, -14
    jne fail
    xor eax, eax
    lea rsi, [r12 - 4097]
    mov edx, 2
    syscall
    cmp rax, -14
    jne fail
    xor eax, eax
    lea rsi, [r12 + 4095]
    mov edx, 2
    syscall
    cmp rax, -14
    jne fail
    xor eax, eax
    xor esi, esi
    syscall
    cmp rax, -14
    jne fail
    xor eax, eax
    xor edx, edx
    syscall
    test rax, rax
    jne fail
    xor eax, eax
    mov edi, 99
    lea rsi, [r12 - 4]
    mov edx, 8
    syscall
    cmp rax, -9
    jne fail
    // Receive two bytes, then a short read of six bytes spanning both
    // stack pages. Check exact bytes and that a following read returns EOF.
    xor eax, eax
    xor edi, edi
    lea rsi, [r12 - 4]
    mov qword ptr [rsi], 0
    mov edx, 2
    syscall
    cmp rax, 2
    jne fail
    xor eax, eax
    lea rsi, [r12 - 2]
    mov edx, 8
    syscall
    cmp rax, 6
    jne fail
    xor eax, eax
    lea rsi, [r12 - 4]
    mov edx, 8
    syscall
    test rax, rax
    jne fail
    movabs rax, 0x0a21736f6d736f43
    cmp [rsi], rax
    jne fail
    // Write the kernel-provided bytes back out from user RW/NX memory.
    mov eax, 1
    mov edi, 1
    mov edx, 8
    syscall
    cmp rax, 8
    jne fail
    mov eax, 1
    lea rsi, [rip + message]
    mov edx, 1
    syscall
    cmp rax, -28
    jne fail
    mov eax, 0x7fffffff
    syscall
    cmp rax, -38
    jne fail
    xor edi, edi
    mov eax, 60
    syscall
    ud2
fail:
    mov edi, 1
    mov eax, 60
    syscall
    ud2
message:
    .ascii "Hello, Cosmos!\n"
message_end:
