Cosmos Gen3 6.7.1 - Update-and-run command and 6.7.z version convention
=======================================================================

Version policy
--------------
From this release onward the downloadable ZIP is Cosmos-6-7-z.zip; releases
increment z only: 6.7.1, 6.7.2, 6.7.3, ...

Installation (existing updater - no manual extraction)
------------------------------------------------------
1. Download Cosmos-6-7-1.zip into your usual Downloads folder.
2. From C:\OSDev\Cosmos-Git run UpdateAndBuild.bat once. This installs the
   two new launcher files and builds as usual WITHOUT launching QEMU.
3. After that you can use the new UpdateAndRun.bat:

   UpdateAndRun.bat
      Applies newer ZIPs, compiles and creates the DevKernel ISO, then starts
      QEMU only when the build succeeds. If the build fails, QEMU NEVER starts
      and it will not run an older ISO as a fallback.

   UpdateAndRun.bat run
      Does NOT check for updates, unpack ZIPs, restore packages, compile,
      publish, or rebuild. It simply finds the newest nonempty .iso in the
      Cosmos checkout (by modification time) and starts it in QEMU.

   UpdateAndBuild.bat
      Original command remains available and unchanged; updates/builds only.

Additional details
------------------
- ISO detection supports x64 (q35, IDE CD) and ARM64 (virt, EDK2,
  virtio-SCSI CD). The existing DevKernel ISO is output-x64\DevKernel.iso.
- The newest ISO wins across all generated ISO locations in the repository.
  Excluded from the search: .git, dotnet/runtime sources, obj, updater
  backups and similar non-output directories.
- Default architecture is x64 if the newest ISO path lacks a CPU marker.
  To override, set COSMOS_QEMU_ARCH=x64 or arm64 in CMD before launching.
- QEMU must be installed or provided by Cosmos tools. PATH, installed QEMU,
  and %LOCALAPPDATA%\Cosmos\Tools\qemu are checked automatically.
  Optional environment overrides: COSMOS_QEMU_X64, COSMOS_QEMU_ARM64.
- The emulator opens its usual window. Guest serial output goes to
  artifacts\qemu\last-serial.log.
- No changes to Cosmos source, NativeAOT, build flags or architecture were
  made in this release. Existing 6.7.0 runtime audit remains available.

Validation
----------
Validated package paths/manifest hashes and checked launcher invariants.
Windows QEMU execution and a fresh DevKernel build must be verified on the
host PC; no claim of successful local QEMU boot is made here.
