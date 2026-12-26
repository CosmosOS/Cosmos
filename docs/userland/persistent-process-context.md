# Persistent foreground process context (x64)

Gen3 0-0-76 advances the bounded native ELF diagnostic from repeatedly
loading LOOP.ELF to resuming a single sealed address space. It is not a
general scheduler or arbitrary ELF execution facility.

## Reference: Cosmospolitan 0-2-79

The design follows the separation in the tested source archive, rather
than copying its scheduler wholesale:

- `src/Common/Kernel/Cosmos.Kernel.Core/Scheduler/ThreadContext.X64.cs`:
  packed IRQ context contains 15 general-purpose registers and the complete
  IRETQ frame, plus XMM, MXCSR and interrupt metadata. Gen3 captures the
  corresponding integer and legacy FP/SSE state for its narrower immutable
  loop, using the architectural FXSAVE64 format for the FP part.
- `src/Common/Kernel/Cosmos.Kernel.Core/Scheduler/ProcessRecord.cs`:
  process lifetime and stop requests are separate from execution context;
  a process owns resources until termination. Gen3 uses the existing
  UnpublishedUserProcess and AddressSpaceLifetime for that ownership.

At 0-0-76 this diagnostic did not save arbitrary FS/GS bases, unsupported
extended components, or scheduler metadata. 0-0-82 adds validated FS/GS
bases for the new immutable TLS workload (see below). No general
user preemption, SMP migration, process table or concurrent user processes
are enabled by this change.

## Contract and safety boundaries

* Exactly one ELF snapshot and initial stack per foreground launch.
* One private root, sealed until final retirement; each slice reserves
  and confirms a CPU membership ticket. Boot CR3 and IDTR are restored
  and borrowed mappings detached before the mapper releases its lock.
* After 255 verified #DB traps the native gate copies the 15 integer
  registers and the five actual IRETQ words to a kernel-stack buffer,
  then appends cumulative instruction count and private CR3.
* The next admission validates the saved root, RIP, CS, flags, RSP, SS,
  and R12; IRETQ restores the frame and all integer registers.
  Native admission still checks the immutable code and initial stack.
* Ctrl-C arrives through the existing keyboard IRQ during the restored
  kernel interval; no keyboard polling. Cancellation is checked before
  the next admission, and the root is retired only after confirmed exit.
* Maximum 300 slices of 255 instructions, with a 100 ms kernel wait.
  The existing BSP retirement IPI must be acknowledged for a PASS.
  A lost IPI follows the existing safe-flush fallback; no PASS is issued.
* A standalone vmbudget invocation retains its previous one-shot
  semantics and the original six-argument native entry point.

## QEMU acceptance

1. Run `loop` and wait for at least two slices, then press Ctrl-C.
2. Serial output should show the same nonzero CR3 for slices 1 and 2;
   through 0-0-81: slice 1: RIP=entry+3, R12=128, steps=255;
   slice 2: RIP=entry, R12=255, steps=510. For 0-0-82 use the TLS-specific
   values below.
   These values are checked from hardware-captured context, not synthesized.
3. Expect a cancellation result with the number of persistent slices,
   one verified retirement IPI and reclaimed frames; shell usable again.
4. Run `loop` again and cancel. A fresh context begins at R12=0; a
   physical root address may legitimately be reused after reclamation.
5. Let `loop` reach its 76500-instruction limit; expect watchdog outcome
   rather than normal exit. Run the existing budget, print and fault
   commands to check the former execution paths remain intact.

The host-native helper test exercises cumulative parity and register
frame copying, but cannot validate Gen3 ring-0 CR3/TSS/IRETQ operations.
Those require the actual kernel build and QEMU run.

### 0-0-78: page-walk Accessed bit and diagnostics

The first hardware run of 0-0-77 completed slice 1 (255 steps, R12=128)
and reclaimed the root, but did not reach slice 2. A subsequent page
walk must accept the CPU-set Accessed bit on all private non-leaf
entries. Previously the inactive walk required exact original flags,
so the second borrow could reject an otherwise valid root. Only bit 5
is disregarded; permissions, huge-page flags, ownership and all other
bits remain checked. This is the same tolerance already used by Gen3
for shared kernel branch comparison. Cosmospolitan 0-2-79's
`src/Common/Kernel/Cosmos.Kernel.Contracts/Memory/X64PageTableEntry.cs`
separates non-leaf table pointers from leaf permissions; its encoder is
not itself a live hardware walk. The new host regression models the
hardware mutation and repeats admission on the same physical root.
The serial log now reports failing slice and reason, plus captured flags.

### 0-0-79: legacy floating-point and SIMD context

The process-owned context now has 22 integer words followed by a
16-byte-aligned 512-byte FXSAVE64 area. Its offset is 176 bytes. The
native probe checks CR0.EM/TS and CR4.OSFXSR before touching FP state.
The BSP mapper lock protects a separate aligned kernel image.

* First admission: save kernel state, initialize a clean process image
  with a nonempty x87 register, non-default FCW/MXCSR, and distinct data
  in every XMM lane. The diagnostic values are not inherited from kernel
  state.
* At each verified slice boundary: FXSAVE64 captures the live user
  state alongside its integer frame. The managed validator checks ST0,
  FCW, FTW, MXCSR and all 16 XMM registers before admitting another slice.
* Subsequent admission: restore from the already captured process image,
  without reinitializing it. On every exit after state activation,
  including a native refusal or contained user exception, restore the
  kernel FXSAVE64 image before returning. Clear the temporary kernel image.
* The immutable ELF loop has no SIMD instructions, so the per-slice
  expected values are stable. Host test wrappers additionally mutate a
  real XMM register between save and resume, and verify the mutation
  survives another round trip. The complete x87/MMX legacy register area
  is saved, but the fixture actively verifies only ST0 and its tag.
* FXSAVE does not preserve AVX/AVX-512 upper lanes, AMX, or other extended
  XSAVE components. The existing two-instruction ELF cannot use them.
  General arbitrary userland will require feature-negotiated XSAVE/XRSTOR
  and a separate TLS policy; do not declare full processor state support.

Run the existing host test:
```sh
bash tests/Gen3ProcessContext/test_persistent_context.sh
```
It executes the actual unprivileged FXSAVE64/FXRSTOR64 helpers on Linux
x64, together with the previous 76,500-step cumulative test. QEMU must
still verify the kernel CR3/IRETQ/IRQ path. On `loop`, expect the first
two serial checkpoints to end in `FX=verified` (same CR3, cumulative
R12/steps). Cancel and repeat, then let a run reach its maximum budget.

### 0-0-80: feature-negotiated extended processor state

The context layout advances to 22 integer words, six negotiated
format words (XCR0 mask, size, four component offsets), four reserved
words, and a 64-byte-aligned 4096-byte standard XSAVE image at offset
256. This is a bounded diagnostic allocation, not an unlimited generic
XSAVE allocator. The separate kernel image is equally aligned and
bounded; both are protected by the BSP mapper lock.

Cosmospolitan 0-2-79's ThreadContext.X64.cs uses a packed 256-byte XMM
area and MXCSR. Its context/lifetime separation remains the reference;
Gen3 deliberately uses architectural XSAVE images instead of copying
that fixed layout for extended state.

* CR0.EM/TS and CR4.OSFXSR are checked as before. If CR4.OSXSAVE is
  clear, retain the verified FXSAVE64/FXRSTOR64 path; do not change
  platform-wide CR4 or XCR0 policy during a private process probe.
* If OSXSAVE is enabled, CPUID leaf 1, CPUID leaf 0xD and XGETBV
  negotiate the active XCR0 mask, size and standard offsets for
  x87, SSE, AVX (YMM upper lanes), opmask and AVX-512 ZMM components.
  Supported mask is a subset of 0xE7 including x87/SSE; exact active
  XCR0 is used on both kernel and process images. Unknown active features
  (e.g. PKRU/AMX), oversized images, unexpected component sizes or
  changed metadata on a resume are refused, not silently truncated.
* Standard XSAVE64/XRSTOR64 (not XSAVEC/XSAVES) use identical selected
  masks. A zeroed initial image has explicit XSTATE_BV and independent
  recognizable patterns in every enabled vector/opmask component.
  XCOMP_BV remains zero. The kernel's original state is restored on
  every exit after activation; the temporary kernel buffer is cleared.
* The managed validation checks captured header, enabled component
  offsets and each payload word at each slice. The immutable ELF has no
  vector instructions, so all expected payloads remain stable.
* The Linux native test calls the same negotiation/save/restore
  helpers, rejects a changed mask/downgrade, checks all enabled payloads
  and kernel restoration, changes a live YMM upper lane and verifies
  that the change survives a further XRSTOR. The host used here reports
  XCR0=0xE7 and a 2688-byte image. On hosts without OSXSAVE this portion
  reports a skip; the legacy and cumulative integer tests still run.
* Fallback is deliberate when the OS has not enabled XSAVE. No claim of
  QEMU XSAVE execution can be made on a fallback-only log. The serial
  slices distinguish `XSAVE=verified mask=0x... size=...` from
  `XSAVE=unavailable (FXSAVE fallback)`. The former is the acceptance
  condition for the extended path; both must retain the same root and
  safely retire on Ctrl-C. General arbitrary ELF, unrestricted xstate
  components, TLS and scheduler/SMP integration remain out of scope.

### 0-0-81: scoped OSXSAVE activation and restoration

The 0-0-80 QEMU run successfully preserved and retired 64 slices
(16,320 instructions), but reported FXSAVE fallback. Inspection of
Gen3's `src/Cosmos.Kernel.Native.X64/CPU/SIMD.s` shows that
`_native_enable_simd` sets CR4.OSFXSR/OSXMMEXCPT but never
CR4.OSXSAVE or XCR0. Cosmospolitan 0-2-79 has the same routine in
`src/x86-64/Kernel/Common/Cosmos.Kernel.Native.X64/CPU/SIMD.s`.
Gen3 already has CPUID support (X86Base_CpuId/RhCpuIdEx and syscall
feature checks); the gap is feature activation, not CPU-ID support.

Do not enable AVX globally while the regular IRQ/scheduler context
preserves only legacy XMM registers. Instead the bounded immutable
fixture, under the BSP IRQ-safe mapper lock, uses the following policy:

1. If CR4.OSXSAVE is already set, negotiate existing XCR0 exactly as
   in 0-0-80. Never change that platform-enabled configuration.
2. Otherwise, check maximum CPUID leaf, CPUID.1:ECX.XSAVE and
   CPUID.0xD supported bits. A CPU without XSAVE stays on legacy FXSAVE.
3. Temporarily enable CR4.OSXSAVE, read the previous XCR0, and select
   old XCR0 OR x87/SSE, plus AVX only when CPUID advertises it and
   the component is supported. Do not implicitly enable AVX-512.
   Preserve already enabled known components, reject unknown ones,
   and check dependencies and supported bits before XSETBV.
4. Read back XCR0, validate size and offsets with existing negotiation,
   save the complete kernel image for the selected mask, then restore
   the independently owned user image. No general interrupt handler
   or managed code executes during the scoped configuration.
5. On return restore boot CR3, restore the kernel XSAVE image while
   XCR0 and OSXSAVE remain active, restore and read back original
   XCR0, then restore and read back original CR4 and IDTR. This also
   reverses a scoped activation if later image validation refuses.
   Do not report success if restoration was not verified.
6. Each slice must match prior negotiated format, activation mode
   and original XCR0. Metadata words 28, 29 and 30 record mode,
   original scoped XCR0 and checked restoration respectively; word
   31 stays reserved. Buffer size and integer layout do not change.

The native host regression exhaustively exercises 131,072 old-mask,
support-mask and AVX-capability combinations; it also checks the
existing real XSAVE/XRSTOR and cumulative instruction paths and the
required restoration ordering. It cannot execute privileged MOV CR4
or XSETBV in Linux userspace. QEMU is the acceptance test for those
operations; unchanged legacy fallback is valid only if CPUID lacks
XSAVE hardware support.

Expected first two serial lines when QEMU exposes XSAVE and AVX:
```text
XSAVE=verified mask=0x7 size=832 scoped XCR0 restored=0x1 CR4=restored
```
The size and original XCR0 are illustrative, not hard-coded
requirements. A mask of 0x3 verifies XSAVE without AVX. Cancel the loop,
repeat it, and check the retirement IPI and subsequent shell/timer
operation. General scheduler/SMP XSAVE support is a separate milestone.


### 0-0-82: process-owned TLS and FS/GS continuation

The 0-0-81 QEMU serial log verified 28 persistent slices (7140 instructions),
scoped XSAVE mask 0x7, 832 bytes and original XCR0=0x1. Following
Cosmospolitan 0-2-79's explicit thread-frame and separate process-resource
model, extend Gen3's bounded context rather than replacing its scheduler.
Cosmospolitan's inspected packed ThreadContext.X64.cs does not itself
contain FS/GS fields; the explicit MSR capture/restore is Gen3-specific.

LOOP.ELF is now a two-PT_LOAD image: the preceding RX fixture page and a
zero-filled RW/NX page at image base+4096 owned by the same sealed ELF
address space. FS points to its start, GS points to byte 64 of that page.
The two stack pages are unchanged; the resident limit is four pages.
The mapper checks the owned page-table path, user/RW/NX leaf and distinct
physical address before borrowing mappings. The ELF snapshot and all
25 instruction bytes are independently admitted. The existing command
disk source fingerprint triggers rebuilding LOOP.ELF after the OS build.

The user loop executes INC FS:[0], INC GS:[0], INC R12, JMP entry.
Native #DB validates the four-phase RIP and R12 on every step. On each
slice boundary it reads IA32_FS_BASE/IA32_GS_BASE, verifies they are the
expected lower addresses, reads the two actual process memory counters
and checks their cumulative values. On resume, the saved and live TLS
values must still match; on fresh admission both memory counters must
be zero. The original kernel FS/GS selectors and bases are read back
before publishing successful restoration, including refusal paths.
No swapgs or modification of IA32_KERNEL_GS_BASE is needed by this fixed
fixture. The XSTATE area now starts at byte 320 (64-byte aligned),
with the previous metadata offsets unchanged.

QEMU acceptance for 0-0-82:
- Run loop, observe two slices and press Ctrl-C. Expect same CR3 and TLS
  bases across slices and the following actual captured values:

| Slice | Steps | RIP relative to entry | R12 | FS count | GS count |
|---|---:|---:|---:|---:|---:|
| 1 | 255 | 21 | 64 | 64 | 64 |
| 2 | 510 | 18 | 127 | 128 | 128 |
| 300 | 76500 | 0 | 19125 | 19125 | 19125 |

- Expect TLS=verified and kernel-FS/GS=restored alongside FX/XSAVE.
- Repeat the loop: counters must restart from zero; run to budget
  and verify reclamation and shell responsiveness. Run budget separately
  to verify the original two-instruction profile.
- Host regression runs all 76500 TLS phase checks using actual user-mode
  FS/GS memory increments via Linux arch_prctl and tests corrupt/stale
  counters and unexpected bases, plus existing FP/XSAVE checks. The
  privileged Gen3 MSR writes, private-root isolation, and real ELF
  loading require the local Gen3 build and QEMU run.

This is not yet general ELF PT_TLS, a user TLS allocation syscall,
arbitrary FS/GS setters, concurrent process scheduling or SMP migration.


### 0-0-83: correct the pre-CR3 TLS instruction allowlist

The 0-0-82 QEMU run rejected slice 1 with status 9 (ELF entry bytes
did not match). Boot CR3 restoration, the retirement IPI, frame
reclamation and subsequent kernel timer ticks were all verified.
Source review found that LOOP_CODE_WORD had been added to the later
mode selection and immutable mapped-code validation, but not the
earlier nonprivileged instruction allowlist. The first check rejected
the new signature before the root switch and CPL3 execution.

Add the exact TLS signature to the earlier allowlist. Require the
persistent supervisor context, 64-byte alignment and existing argument,
stack and RX-page bounds. The later full 25-byte comparison and TLS
memory checks remain unchanged. Distinct status codes 23-26 separate
pre-switch TLS context refusal, full fixture mismatch, initial or
resumed TLS memory mismatch, and actual captured FS/GS state mismatch.
Legacy BUDGET.ELF still uses its original admission behavior.

The host regression enters the production nonprivileged allowlist and
stops just before privileged root validation. It checks the exact TLS
signature, missing/low/misaligned context, malformed argc, page and
stack bounds, unknown signature and legacy admission. This specifically
covers the gate that was missed in 0-0-82. Real kernel/QEMU execution
still needs to be verified against the acceptance table above.


### 0-0-84: full-budget and fresh-process acceptance

QEMU evidence from the 0-0-83 run (serial log 20261225-020146):
- Slice 1 / 255 instructions: CR3=0x214000, RIP=0x10000400115,
  R12=64, FS=0x10000401000, GS=0x10000401040, both counters=64.
- Slice 2 / 510 instructions: the same CR3 and bases,
  RIP=0x10000400112, R12=127, both counters=128.
- Both reported FX=verified, XSAVE mask=0x7 size=832, scoped original
  XCR0=0x1 restored, CR4 restored and kernel FS/GS restored.
- 42 slices / 10710 verified instructions, retirement IPI acknowledged,
  private frames reclaimed once, and subsequent kernel timer ticks.
  The earlier summary did not explicitly record the termination cause.

The new optional `loop verify` command performs two independent full-bound
runs on the local boot CPU, using the same immutable ELF snapshot but
preparing each sealed process separately. The prior process's using scope
ends before the next is prepared. Each must complete 300 slices and 76500
verified instructions and retire successfully; otherwise the command
fails or cancels and does not publish the aggregate PASS. Physical frame
reuse is legitimate after retirement. The shorter 10 ms inter-slice
wait is used only by the verification command; the original `loop`
retains its 100 ms wait and Ctrl-C cancellation semantics.

Before initial admission, the native gate now checks all 512 quadwords
in the allocated TLS page for zero and refuses stale data rather than
clearing it. Context word 36 is set only after this check succeeds,
and both native resume/capture and managed verification require it.
The marker is inside the existing 320-byte context header; XSTATE
offset and all previously negotiated state fields are unchanged.
This follows Cosmospolitan's separation between saved thread registers
and process-owned memory/lifetime, without importing its scheduler.

Serial output now includes the actual last verified hardware counters,
RIP, R12, identity and the termination reason after successful retirement.
A cancellation before the first actual slice is explicitly reported as
such and is not a verified execution PASS.

QEMU acceptance checklist:
1. Run `loop verify` without pressing Ctrl-C. Each fresh first slice
   must report `fresh-TLS-page=verified` with counters 64/64.
2. Expect two `[vmloop] final outcome=budget slices=300 steps=76500`
   lines with R12=19125, FS-count=19125, GS-count=19125, each preceded
   by successful retirement. The shell reports the aggregate
   `PASS vmloopverify` (600 slices, 153000 instructions).
3. Run `loop`, press Ctrl-C and verify `final outcome=cancelled`,
   the actual completed slice count and frame reclamation. Restart it
   and check the fresh marker again.
4. Check existing `budget 16` and `print` commands and continued timer/
   shell responsiveness. Do not claim upstream readiness without these
   local build and QEMU results.

The host tests exercise two 300-slice rounds, the real admission
allowlist, actual host FS/GS memory increments, rejection of a dirty
non-counter word anywhere in the TLS page, a missing/corrupt fresh
marker, legacy stepping, and FP/XSAVE restoration. The host cannot prove
Gen3 physical frame ownership or the privileged CR3/MSR/TSS paths;
those remain the purpose of the two actual QEMU runs.


### 0-0-85: recorded 0-0-84 runtime acceptance

Status: **PASS — bounded x64 boot-CPU foreground process context.**

Two independent QEMU serial logs recorded on 2026-12-25 prove the full
execution bound and post-cancellation regressions. These are results
from the running Gen3 kernel, not estimates from the Linux host model.

| Serial log | Workload | Verified slices | Verified instructions | Final outcome |
|---|---|---:|---:|---|
| 021458 | Full run 1 | 300 | 76500 | Budget |
| 021458 | Full run 2 | 300 | 76500 | Budget |
| 021458 | Foreground loop | 33 | 8415 | Cancelled |
| 021735 | Full run 1 | 300 | 76500 | Budget |
| 021735 | Full run 2 | 300 | 76500 | Budget |
| 021735 | Foreground loop | 45 | 11475 | Cancelled |

Total across both logs: 1278 persistent slices, 325890 verified
instructions and six successful independent process retirements.
In each full run R12, FS counter and GS counter reached 19125.
In the 33-slice cancellation all three reached 2104; in the
45-slice cancellation they reached 2869. The first slice of each
process reported fresh-TLS-page=verified and counters 64/64; the
second slice reported 128/128. CR3, FS and GS bases stayed constant
during execution. The same reclaimed physical root address was
reused across launches; this is not evidence of concurrent roots.

Representative actual final lines from the 021735 log:

```text
[vmloop] final outcome=budget slices=300 steps=76500 CR3=0x214000 RIP=0x10000400100 R12=19125 FS-count=19125 GS-count=19125 fresh-TLS-page=verified kernel-FS/GS=restored
[vmloop] final outcome=cancelled slices=45 steps=11475 CR3=0x214000 RIP=0x10000400115 R12=2869 FS-count=2869 GS-count=2869 fresh-TLS-page=verified kernel-FS/GS=restored
```

The 021735 log also verifies both legacy regressions before and after
the persistent runs: `budget 16` completed exactly 16 instructions,
and `print` captured the real write from the independently built ELF.
Both commands retired their private roots and restored boot state.
The final log shows continuing LAPIC timer ticks and kernel execution.

QEMU's negotiated XSAVE mask was 0x7 with an 832-byte standard image.
The original XCR0=0x1 and CR4 were restored; FX and FS/GS restoration
were verified on the captured slices. The host regression separately
passed the legacy FX roundtrip, modified XMM/YMM persistence, XSAVE
mask 0xe7 (2688 bytes on the host), scoped mask selection, instruction
allowlist and negative TLS tests. The two-full-run host test exercised
153000 verified instructions. No runtime diagnostic failure appears in
the two acceptance logs. Build warning and test-suite counts are not
in these serial logs and must not be inferred from them.

#### Upstream scope

This milestone delivers a bounded, synchronous foreground execution
facility for an exact immutable native ELF on the boot CPU. The process
owns its private root, user stack, TLS memory and lifetime until a
confirmed retirement. It saves/restores the CPU-captured integer frame,
FP/SIMD state and the negotiated extended state, with precise kernel
state readback. Cancellation is cooperative at slice boundaries, not
asynchronous arbitrary-user-code interruption.

The approach references Cosmospolitan's packed x64 thread context and
separate process lifetime/resource ownership
(`ThreadContext.X64.cs` and `ProcessRecord.cs` in Cosmospolitan
0-2-79). Gen3's explicit scoped XSAVE and FS/GS validation is specific
to its bounded implementation, not a claim that Cosmospolitan's
scheduler has been ported wholesale.

Not delivered by this milestone: general arbitrary ELF execution,
general PT_TLS or user FS/GS setters, timer-driven Ring 3 preemption,
scheduler-integrated user processes, SMP migration, or independently
runnable managed applications. The next step is scheduler integration
and must be reviewed and tested separately. The recorded acceptance
does not establish upstream CI results; the pull request must still
be reviewed against its actual base and tested by upstream.
