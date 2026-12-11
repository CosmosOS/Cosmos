Cosmos OS 0.0.76 — Repair invalid 0.0.75 manifest and integrate managed SMP GC hooks

0.0.75 failed before extraction because cosmos-update.json omitted required product and releaseType fields.
This delta is based on the working committed 0.0.74 version; 0.0.75 did not install.

The update contains a checked PowerShell integration script. It does NOT automatically edit the three existing source files on extraction. Do not mistake old diagnostic audit logs for a fresh build.

Installation:
1. Place Cosmos-0-0-76.zip into C:\Users\daves\Documents\Downloads
2. Run UpdateAndRun.bat to apply the delta. It may compile/run unintegrated sources on this first pass.
3. From C:\OSDev\Cosmos-Git run:
   powershell -NoProfile -ExecutionPolicy Bypass -File tools\ApplyManagedSmpGc76.ps1
4. Run UpdateAndRun.bat again to rebuild and launch QEMU with the integrated sources.

The script patches:
- SchedulerManager.GetCurrentCpuId hardware ID bridge
- SchedulerManager.OnTimerInterrupt GC handshake
- GarbageCollector.Collect shared heap STW lock
- GarbageCollector.Mark peer-stack scan after acknowledgement

Backups are retained in .before-smp-gc-76.bak. Full Windows build and QEMU runtime not verified here.
