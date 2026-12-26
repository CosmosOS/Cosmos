# Ctrl-C and a cancellable native workload (0.0.75)

LOOP.ELF is built and deployed automatically. Type `loop` and press Ctrl-C
while it runs. A successful cancellation returns to the shell with a distinct
Cancelled result and reports the number of completed, verified native slices.
The limit is 300 slices of 255 instructions, separated by 100 ms timer waits
(roughly 30 seconds plus slice execution and cleanup); no arguments are needed.

The keyboard manager consumes a Ctrl-C key-down event only while this
foreground workload belongs to the active local console. It sets a cancellation
latch in the existing keyboard event path, without polling a device, running
cleanup from the interrupt handler, or consuming unrelated keys. The latch
is released on every returning path; subsequent commands are unaffected.
Ctrl-Alt-C is not intercepted.

The loader recognizes the exact loop image, not the filename. The original
0.0.75 implementation used fresh bounded Ring 3 runs for each slice.
Since 0.0.76, the same sealed process survives across slices, and since
0.0.82 the loop exercises its own FS/GS-relative TLS counters.
Kernel state is restored at each checkpoint, but the process address
space is retired only after termination. If a slice fails, the workload
returns failure rather than reporting successful cancellation. Ctrl-C
is not yet a general signal to arbitrary ELF applications.

Test: run `loop`, press Ctrl-C, then `print` and `budget 16`. Repeat
`loop` and cancel again to verify the latch is cleared. A complete uncancelled
run must return at its bound. Test `loop 1` to verify it refuses unknown arguments.
Since 0.0.84, `loop verify` runs two separate full-budget processes with
fresh TLS page checks, retaining foreground cancellation. See
[persistent process context](persistent-process-context.md) for acceptance.


## Verified acceptance (0.0.84, 2026-12-25)

Two serial logs verified four full-bound runs and two separate
cancellations (33 and 45 completed slices). Each successful process
reported one retirement with kernel state restored. The final log also
records successful `budget 16` and `print` executions on either side of
the persistent workload. See the 0-0-85 acceptance record in
[persistent process context](persistent-process-context.md) for the
exact counter values and the remaining scope limitations.
