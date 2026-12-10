# SMP 0.0.55: AP-local software interrupts

The screenshot from 0.0.54 showed native APs online, but with IDTR=0, IF=0
and BSP x2APIC mode disabled; hardware IPI testing correctly skipped.

0.0.55 introduces **software interrupt self-testing** rather than forcing
x2APIC mode changes. The AP first installs an IDT while IF stays zero.
The BSP places one test request in that AP's mailbox; the AP executes
`int $0xf2`; the native handler atomically increments a counter and
returns via `iretq`. The BSP checks the epoch, the single handler event
and the target's hardware-reported APIC ID.

## Verification categories

- `smpirq`: read-only CPU interrupt capability snapshot.
- `smpsoftirq`: AP-local software interrupt test; not a hardware IPI.
- `smpipi`: targeted x2APIC hardware IPI; still skips if disabled.
- `test smp-softirq`: extended test integrated with test reporting.

No managed multicore scheduling, AP-local timer or hardware IPI is
claimed by this milestone.
