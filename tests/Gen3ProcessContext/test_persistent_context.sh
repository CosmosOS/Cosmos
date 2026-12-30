#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../.."
python3 - <<'PYTHON'
"""Linux x64 host test of the real nonprivileged native continuation helpers."""
from pathlib import Path
import subprocess
import tempfile

ROOT = Path.cwd()
SOURCE = ROOT / "src/Cosmos.Kernel.Native.X64/CPU/CpuOps.s"
WRAPPERS = """
.text
.global test_reset
test_reset:
    mov [rip+.Luser_run_rip],rdi
    mov [rip+.Luser_run_usp],rsi
    mov [rip+.Lbudget_limit],rdx
    mov [rip+.Lbudget_prior],rcx
    mov [rip+.Luser_run_root],r8
    mov qword ptr [rip+.Lbudget_steps],0
    mov qword ptr [rip+.Lbudget_tls_mode],0
    mov qword ptr [rip+.Lsyscall_mode],7
    mov qword ptr [rip+.Lsyscall_output_count],0
    mov qword ptr [rip+.Lsyscall_phase],0
    ret
// Enter the real production instruction allowlist with synthetic addresses.
// The test assembler below stops at the successful pre-CR3 boundary.
.global test_admit_word
test_admit_word:
    mov [rip+.Lbudget_context],r8
    mov r8,rdi
    mov r9,rsi
    jmp .Luser_check_code_word
.global test_tls_mode
test_tls_mode:
    mov qword ptr [rip+.Lbudget_tls_mode],1
    ret
.global test_check_tls
test_check_tls:
    jmp .Lbudget_check_tls
// Linux host: temporarily set FS/GS with raw arch_prctl syscalls.
// No libc, stack protector or other TLS-using code until restored.
// RDI=base, RSI=old FS, RDX=old GS, RCX=phase (1=FS, 2=GS).
.global test_tls_inc
test_tls_inc:
    push r12
    push r13
    push r14
    push r15
    mov r12,rcx
    mov r13,rdi
    mov r14,rsi
    mov r15,rdx
    mov eax,158
    mov edi,0x1002
    mov rsi,r13
    syscall
    test rax,rax
    jne tls_host_fail
    mov eax,158
    mov edi,0x1001
    lea rsi,[r13+64]
    syscall
    test rax,rax
    jne tls_host_fail
    cmp r12,1
    jne tls_host_gs
    .byte 0x64,0x48,0xff,0x04,0x25,0,0,0,0
    jmp tls_host_restore
tls_host_gs:
    .byte 0x65,0x48,0xff,0x04,0x25,0,0,0,0
tls_host_restore:
    mov eax,158
    mov edi,0x1001
    mov rsi,r15
    syscall
    test rax,rax
    jne tls_host_fail
    mov eax,158
    mov edi,0x1002
    mov rsi,r14
    syscall
    test rax,rax
    jne tls_host_fail
    pop r15
    pop r14
    pop r13
    pop r12
    ret
tls_host_fail:
    ud2
.global test_step
test_step:
    jmp .Lbudget_step
.global test_capture
test_capture:
    cld
    jmp .Lbudget_copy_context
// RDI=context base, ESI=first entry, EDX=OSXSAVE.
.global test_choose_scope
test_choose_scope:
    jmp .Lbudget_choose_scoped_mask
.global test_configure
test_configure:
    cld
    jmp .Lbudget_xstate_configure
// RDI=process image, ESI=first entry, RDX=kernel before, RCX=kernel after,
// R8D=mutation (1=XMM, 2=YMM). All buffers are 64-byte aligned.
.global test_fx_cycle
test_fx_cycle:
    cld
    push r12
    push r13
    push r14
    push r15
    mov r12,rdi
    mov r13,rdx
    mov r14,rcx
    mov r15d,r8d
    mov rdi,r13
    call .Lbudget_save_image
    mov rdi,r12
    call .Lbudget_fx_begin
    cmp r15d,1
    jne no_xmm_mutation
    pxor xmm1,xmm15
no_xmm_mutation:
    cmp r15d,2
    jne no_ymm_mutation
    vxorps ymm0,ymm0,ymm0
no_ymm_mutation:
    mov rdi,r12
    call .Lbudget_save_image
    call .Lbudget_fx_end
    mov rdi,r14
    call .Lbudget_save_image
    pop r15
    pop r14
    pop r13
    pop r12
    ret
.global test_publish
test_publish:
    mov qword ptr [rip+.Lsyscall_phase],3
    ret
"""

C = r"""
#include <assert.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>
#include <cpuid.h>
#include <unistd.h>
#include <sys/syscall.h>
#include <asm/prctl.h>
extern void test_reset(uint64_t, uint64_t, uint64_t, uint64_t, uint64_t);
extern int test_admit_word(uint64_t,uint64_t,uint64_t,uint64_t,uint64_t);
extern void test_tls_mode(void);
extern int test_check_tls(uint64_t*);
extern void test_tls_inc(uint64_t*,uint64_t,uint64_t,uint64_t);
extern int test_step(uint64_t, uint64_t, uint64_t, uint64_t);
extern void test_capture(uint64_t*, const uint64_t*);
extern void test_publish(void);
extern unsigned _native_cpu_copy_syscall_output(void*, uint64_t);
extern unsigned test_choose_scope(unsigned,unsigned,unsigned);
extern int test_configure(uint64_t*,unsigned,unsigned);
extern void test_fx_cycle(uint64_t*, unsigned, uint64_t*, uint64_t*, unsigned);
static void verify_kernel(const uint64_t* before, const uint64_t* after) {
    // FCW, FSW, FTW, MXCSR and all XMM lanes. Empty x87 register
    // payloads/FIP/FDP are not a meaningful architectural comparison.
    assert((before[0]&0xffffffffffULL)==(after[0]&0xffffffffffULL));
    assert((before[3]&0xffffffffULL)==(after[3]&0xffffffffULL));
    assert(memcmp(before+20,after+20,32*sizeof(uint64_t))==0);
}
static void verify_fp(const uint64_t* image) {
    assert((image[0]&0xffff)==0x077f);
    assert(((image[0]>>32)&0xff)==1);
    assert((image[3]&0xffffffff)==0x3f80);
    assert(image[4]==0x8000000000000000ULL);
    assert((image[5]&0xffff)==0x3fff);
}
static void fp_roundtrip(void) {
    _Alignas(64) uint64_t context[40+512]={0}, before[512]={0}, after[512]={0};
    uint64_t* process=context+40;
    assert(test_configure(context,1,0)==1);
    assert(context[22]==0 && context[23]==512);
    const uint64_t seed=0x4758334658500000ULL;
    test_fx_cycle(process,1,before,after,0);
    verify_kernel(before,after);
    verify_fp(process);
    for(unsigned i=0;i<32;i++) assert(process[20+i]==seed+i);
    // Change an actual XMM register after resuming, save it, and prove
    // the next resume uses the changed image rather than reinitializing.
    test_fx_cycle(process,0,before,after,1);
    verify_kernel(before,after);
    verify_fp(process);
    assert(process[22]==((seed+2)^(seed+30)));
    assert(process[23]==((seed+3)^(seed+31)));
    test_fx_cycle(process,0,before,after,0);
    verify_kernel(before,after);
    verify_fp(process);
    assert(process[22]==((seed+2)^(seed+30)));
    assert(process[23]==((seed+3)^(seed+31)));
    for(unsigned i=0;i<32;i++) if(i!=2 && i!=3) assert(process[20+i]==seed+i);
    puts("PASS hardware x87, 16 XMM registers, MXCSR, modified XMM resume, kernel FX state restored");
}
static void verify_extended_kernel(const uint64_t* before, const uint64_t* after,
                                   const uint64_t* context) {
    verify_kernel(before,after);
    assert(before[64]==after[64] && before[65]==0 && after[65]==0);
    const unsigned bits[]={2,5,6,7}, sizes[]={256,64,512,1024};
    for(unsigned i=0;i<4;i++) if(before[64]&(1ULL<<bits[i])) {
        const size_t offset=context[24+i];
        assert(memcmp((const char*)before+offset,(const char*)after+offset,sizes[i])==0);
    }
}
static void scoped_policy(void) {
    const unsigned avx=0x10000000U;
    // Typical boot XCR0=1; preserve SSE even if AVX is unavailable.
    assert(test_choose_scope(1,3,0)==3);
    assert(test_choose_scope(1,7,avx)==7);
    assert(test_choose_scope(1,7,0)==3);
    assert(test_choose_scope(1,3,avx)==3);
    assert(test_choose_scope(3,7,avx)==7);
    assert(test_choose_scope(7,7,avx)==7);
    // Existing extended state is never narrowed.
    assert(test_choose_scope(0xe7,0xe7,avx)==0xe7);
    assert(test_choose_scope(0xe7,7,avx)==0);
    assert(test_choose_scope(0,7,avx)==0);
    assert(test_choose_scope(1,1,avx)==0);
    assert(test_choose_scope(5,7,avx)==0);
    assert(test_choose_scope(7,7,0)==0);
    assert(test_choose_scope(0x27,0xe7,avx)==0);
    assert(test_choose_scope(0xe3,0xe7,avx)==0);
    assert(test_choose_scope(0x207,0x207,avx)==0);
    // Exhaust all allowed bits and capability combinations, ensuring
    // every accepted target includes old bits, x87 and SSE, and is supported.
    for(unsigned old=0;old<256;++old)
      for(unsigned support=0;support<256;++support)
        for(unsigned enabled=0;enabled<2;++enabled) {
            unsigned target=test_choose_scope(old,support,enabled?avx:0);
            if(!target) continue;
            assert((target&old)==old && (target&3)==3);
            assert((target&~support)==0 && (target&~0xe7U)==0);
            assert(!(target&4)||enabled);
            assert(!(target&0xe0)||((target&0xe4)==0xe4));
        }
    puts("PASS scoped XCR0 selection: 131072 combinations, dependencies, no narrowing");
}
static void xstate_roundtrip(void) {
    unsigned a,b,c,d;
    __cpuid(1,a,b,c,d);
    if((c&0x0c000000)!=0x0c000000) { puts("SKIP host OSXSAVE not enabled"); return; }
    __asm__ volatile("xgetbv":"=a"(a),"=d"(d):"c"(0));
    if(d || (a&~0xe7U) || (a&3)!=3) {
        _Alignas(64) uint64_t rejected[32+512]={0};
        assert(test_configure(rejected,1,1)==0);
        puts("PASS host unsupported active XCR0 rejected"); return;
    }
    _Alignas(64) uint64_t context[40+512]={0}, before[512]={0}, after[512]={0};
    uint64_t* image=context+40;
    assert(test_configure(context,1,1)==1);
    assert(context[22]==a && context[23]>=576 && context[23]<=4096);
    uint64_t mask=context[22];
    assert(test_configure(context,0,1)==1);
    context[22]^=4;
    assert(test_configure(context,0,1)==0);
    context[22]=mask;
    assert(test_configure(context,0,0)==0); // no silent downgrade
    assert(test_configure(context,0,1)==1);
    test_fx_cycle(image,1,before,after,0);
    verify_extended_kernel(before,after,context);
    verify_fp(image);
    assert(image[64]==mask && image[65]==0);
    const unsigned bits[]={2,5,6,7}, sizes[]={256,64,512,1024};
    for(unsigned i=0;i<4;i++) if(mask&(1ULL<<bits[i])) {
        unsigned offset=(unsigned)context[24+i]/8;
        for(unsigned j=0;j<sizes[i]/8;j++) assert(image[offset+j]==0x4758335853000000ULL+i);
    }
    if(mask&4) {
        unsigned offset=(unsigned)context[24]/8;
        memset(before,0,sizeof(before)); memset(after,0,sizeof(after));
        test_fx_cycle(image,0,before,after,2);
        verify_extended_kernel(before,after,context);
        assert(image[offset]==0 && image[offset+1]==0);
        assert(image[offset+2]==0x4758335853000000ULL);
        memset(before,0,sizeof(before)); memset(after,0,sizeof(after));
        test_fx_cycle(image,0,before,after,0);
        verify_extended_kernel(before,after,context);
        assert(image[offset]==0 && image[offset+1]==0);
        assert(image[offset+2]==0x4758335853000000ULL);
        puts("PASS mutated YMM upper lanes survive further XRSTOR");
    }
    printf("PASS hardware XSAVE/XRSTOR mask=0x%llx bytes=%llu, enabled components, kernel state, config mismatch\n",
        (unsigned long long)mask,(unsigned long long)context[23]);
}
static void tls_admission(void) {
    const uint64_t loop=0x0000002504ff4864ULL, budget=0x900b0ffbebc4ff49ULL;
    const uint64_t context=0xffff800000001000ULL, ip=0x400100, sp=0x600f00;
    assert(test_admit_word(loop,2,ip,sp,context)==1);
    assert(test_admit_word(loop,2,ip,sp,0)==23);
    assert(test_admit_word(loop,2,ip,sp,0x1000)==23);
    assert(test_admit_word(loop,2,ip,sp,context+8)==23);
    assert(test_admit_word(loop,1,ip,sp,context)==9);
    assert(test_admit_word(loop,3,ip,sp,context)==9);
    assert(test_admit_word(loop,2,0x400ff0,sp,context)==11);
    assert(test_admit_word(loop,2,ip,0x2000,context)==11);
    assert(test_admit_word(loop^1,2,ip,sp,context)==9);
    assert(test_admit_word(budget,2,ip,sp,0)==1);
    puts("PASS native pre-CR3 instruction allowlist: TLS admission, malformed inputs, legacy budget");
}
static void tls_roundtrip(void) {
    static _Alignas(4096) uint64_t pages[1024];
    uint64_t* tls=pages+512;
    const uint64_t ip=(uint64_t)pages+256, sp=0x600f00, root=0x12345000;
    uint64_t oldfs=0, oldgs=0, fs=0, gs=0;
    assert(syscall(SYS_arch_prctl,ARCH_GET_FS,&oldfs)==0);
    assert(syscall(SYS_arch_prctl,ARCH_GET_GS,&oldgs)==0);
    uint64_t saved[40]={0}, total=0;
    static const uint64_t offsets[]={0,9,18,21};
    // Model two separate loader preparations, deliberately reusing the
    // same host backing address after verifying stale contents are refused.
    for(unsigned run=0;run<2;run++) {
      memset(saved,0,sizeof(saved));
      memset(tls,0,4096);
      total=0;
      test_reset(ip,sp,255,0,root);
      test_tls_mode();
      tls[511]=1;
      assert(test_check_tls(saved)==0 && saved[36]==0);
      tls[511]=0;
      saved[36]=1;
      assert(test_check_tls(saved)==0);
      saved[36]=0;
      for(unsigned slice=0;slice<300;slice++) {
        test_reset(ip,sp,255,total,root);
        test_tls_mode();
        assert(test_check_tls(saved)==1);
        assert(saved[32]==(uint64_t)tls && saved[33]==(uint64_t)(tls+8) && saved[36]==1);
        for(unsigned i=1;i<=255;i++) {
            uint64_t step=total+i, phase=step&3, rip=ip+offsets[phase], r12=(step+1)/4;
            if(phase==1 || phase==2) test_tls_inc(tls,oldfs,oldgs,phase);
            assert(test_step(rip+1,sp,0x102,r12)==0);
            assert(test_step(rip,sp,0x102,r12+1)==0);
            assert(test_step(rip,sp,0x102,r12)==(i==255?2:1));
        }
        total+=255;
        saved[20]=total;
        saved[34]=tls[0]; saved[35]=tls[8];
        assert(saved[34]==(total+3)/4 && saved[35]==(total+2)/4);
        assert(test_check_tls(saved)==1);
        saved[36]=0;
        assert(test_check_tls(saved)==0);
        saved[36]=1;
        tls[0]++;
        assert(test_check_tls(saved)==0);
        tls[0]--;
        saved[33]+=8;
        assert(test_check_tls(saved)==0);
        saved[33]-=8;
        assert(test_check_tls(saved)==1);
        assert(syscall(SYS_arch_prctl,ARCH_GET_FS,&fs)==0 && fs==oldfs);
        assert(syscall(SYS_arch_prctl,ARCH_GET_GS,&gs)==0 && gs==oldgs);
    }
      assert(total==76500 && tls[0]==19125 && tls[8]==19125);
      memset(saved,0,sizeof(saved));
      assert(test_check_tls(saved)==0); // stale TLS rejected even at reused address
    }
    puts("PASS TLS: two independent 300-slice runs, 153000 steps, actual FS/GS increments, whole-page zero check, stale/corrupt state refused, host bases restored");
}
int main(void) {
    const uint64_t ip=0x400100, sp=0x600f00, root=0x12345000;
    uint64_t total=0, saved[22]={0};
    for (unsigned slice=0; slice<300; ++slice) {
        test_reset(ip, sp, 255, total, root);
        for (unsigned i=1; i<=255; ++i) {
            const uint64_t next=total+i, rip=ip+3*(next&1), r12=(next+1)/2;
            assert(test_step(rip^3,sp,0x102,r12)==0);
            assert(test_step(rip,sp+8,0x102,r12)==0);
            assert(test_step(rip,sp,0x102,r12+1)==0);
            assert(test_step(rip,sp,0x302,r12)==0);
            assert(test_step(rip,sp,0x102,r12)==(i==255?2:1));
        }
        total+=255;
        uint64_t frame[20];
        for (unsigned i=0;i<20;++i) frame[i]=0x43210000+i;
        frame[3]=(total+1)/2; frame[15]=ip+3*(total&1); frame[18]=sp;
        test_capture(saved,frame);
        for (unsigned i=0;i<20;++i) assert(saved[i]==frame[i]);
        assert(saved[20]==total && saved[21]==root);
        unsigned char out=0;
        assert(_native_cpu_copy_syscall_output(&out,1)==0);
        test_publish();
        assert(_native_cpu_copy_syscall_output(&out,1)==1 && out==255);
        assert(_native_cpu_copy_syscall_output(&out,1)==0);
    }
    assert(total==76500 && saved[3]==38250 && saved[15]==ip);
    test_reset(ip,sp,1,0,root);
    assert(test_step(ip+3,sp,0x102,1)==2);
    puts("PASS 300 cumulative slices, 76500 steps, frame copy, root identity, one-shot output, fresh process");
    tls_admission();
    tls_roundtrip();
    fp_roundtrip();
    scoped_policy();
    xstate_roundtrip();
    return 0;
}
"""

source = SOURCE.read_text()
restore = source.split(".Luser_restore:", 1)[1].split(".Lsyscall_cpu_missing:", 1)[0]
assert restore.index("call    .Lbudget_fx_end") < restore.index("call    .Lbudget_scope_end") < restore.index("mov     cr4, rax")
assert restore.index("mov     cr4, rax") < restore.index("lidt") < restore.index("mov     qword ptr [rax+240], 1")
assert restore.index("cmp     rax, [rip + .Luser_run_gs]") < restore.index("lidt")
# Compare all native admission bytes with the C# immutable ELF encoder.
import re
native = source.split(".Ltls_fixture:",1)[1].split(".Ltls_fixture_end:",1)[0]
managed = (ROOT/"src/Cosmos.Kernel.System/Processes/Elf/Gen3StaticElfImage.cs").read_text()
managed = managed.split("ReadOnlySpan<byte> LoopProgram =>",1)[1].split("];",1)[0]
def octets(lines):
    return bytes(int(n,0) for n in re.findall(r"0x[0-9a-fA-F]+|\b0\b", "\n".join(x.split("//")[0] for x in lines.splitlines())))
assert octets(native) == octets(managed) and len(octets(native)) == 25
with tempfile.TemporaryDirectory() as tmp:
    directory = Path(tmp)
    asm = directory / "cpu.s"
    # Execute the actual allowlist, not a duplicate of its logic. Stop at
    # the first successful boundary before privileged CR3 validation.
    assert source.count(".Luser_code_allowed:") == 1
    instrumented = source.replace(".Luser_code_allowed:",
        ".Luser_code_allowed:\n    mov eax,1\n    ret")
    asm.write_text("\n".join(line.split("//", 1)[0] for line in instrumented.splitlines()) + "\n" + WRAPPERS)
    c = directory / "test.c"
    c.write_text(C)
    binary = directory / "test"
    subprocess.run(["gcc", "-no-pie", "-Wall", "-Wextra", "-Werror", str(c), str(asm), "-o", str(binary)], check=True)
    subprocess.run([str(binary)], check=True)
PYTHON
