Cosmos Gen3 DevKernel — release 0.0.21 (incremental over 0.0.20)
====================================================================

WHAT CHANGED
- The example DevKernel uses drive names A..Z, AA..ZZ, AAA... and
  one-based partition numbers. The fixed boot disk always maps to A,
  irrespective of hardware scan order: Boot is A 1, Users is A 2.
  This is an example presentation policy in Storage/DriveIdentifiers.cs;
  Cosmos itself does not impose DOS/Unix/Windows naming.
- lspart hides the protected boot partition from standard-user sessions.
  The locally booted primary development console is administrator mode,
  and spawned/remote shells default to standard user mode.
  This is a demonstration shell access policy, NOT an authenticated
  operating-system security boundary. A production OS needs user login,
  kernel-enforced access controls, and filesystem permissions.
- Boot partition remains read-only by policy for shell partitioning;
  neither normal nor administrator shells can format, delete or mount it.
  Administrators can see its partition metadata in lspart and have
  raw-block inspection (diskread), while ordinary users cannot.
- New fsinfo command displays the supported FAT variants and exact
  format abbreviation; fat, fat12, fat16, fat32 are implemented.
- Console's existing Left/Right, Home/End, Backspace/Delete line editing
  remains; Up/Down now recall past commands, independently for each shell
  session. Draft line is restored by pressing Down past newest history.
  History is bounded (128 lines per session) and enabled only while the
  shell reads a command; ordinary password prompts don't opt in.

COMMANDS (DevKernel example)
  whoami                    - show whether the shell is Admin or User
  lspart                    - list visible partition slots (A 1 admin only)
  fsinfo                    - list valid filesystem format codes
  format A 2 fat32          - format initially unformatted Users partition
  users use A 2             - activate it as the writable default
  mount A 2 /Users          - mount a FAT volume by explicit path
  mkpart B 100              - create a 100-MiB partition on drive B
  rmpart B 1                - delete partition 1 on B (admin only)
  diskinfo                  - list disks by A, B, C, ...

The existing fixed disk under %%LOCALAPPDATA%%\Cosmos\Disks is reused;
this update does not recreate or reformat it. QEMU defaults to four CPUs.

VALIDATION
Static release regressions and foundation audit were run in the local
container. Windows dotnet compilation and QEMU execution are not available
there; compilation / boot still needs verification with UpdateAndRun.bat.
