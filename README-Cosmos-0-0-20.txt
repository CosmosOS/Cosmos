Cosmos Gen3 Multi-Kernel 0.0.20 — persistent QEMU fixed disk
================================================================

What changes
------------
For the Windows UpdateAndRun.bat launcher (x64 DevKernel), QEMU now boots its
ELF kernel through a fixed SATA hard-disk image rather than an ISO/CD drive.
The ISO is still built as an artifact, and ARM64 keeps its prior ISO boot path.
The disk is MBR-partitioned (not GPT) so the existing Cosmos partition editor
can change the second partition without invalidating GPT checksums.

Disk image (created ONCE, kept between builds and reboots):
  %LOCALAPPDATA%\Cosmos\Disks\DevKernel-x64.img
  Disk: 2 GiB raw image, suitable for QEMU's AHCI/SATA controller
  Partition 0: 512 MiB FAT32, LBA 2048, ACTIVE — PROTECTED BOOT PARTITION
    /boot/DevKernel.elf        (kernel executable, ELF64, NOT EFI)
    /boot/limine/limine.conf  (Limine configuration)
    /boot/limine/limine-bios.sys (Limine BIOS second stage)
    /EFI/BOOT/BOOTX64.EFI     (UEFI loader, NOT the kernel)
  Partition 1: ~1.5 GiB, initially UNFORMATTED and available for user data.

The first successful launch creates a temporary image, populates FAT32, installs
Limine BIOS code in the MBR and pre-partition gap, and then publishes the image.
Every later launch verifies the existing image and refreshes ONLY the boot
partition's FAT32 metadata, directories and boot files. The second partition
and its data bytes are never rewritten or reformatted by this launcher.

The guest's storage and FAT options remain optional. If the user partition is
not yet FAT-formatted the shell works, but no user volume is auto-mounted.

Guest shell commands
--------------------
  lspart                      List disks and partitions.
  format <disk> <part> fat32  Format the *data* partition as FAT32.
  users status                Show logical Users default storage status.
  users use <disk> <part>     Mount second partition as logical Users and
                              change the current shell's default directory.
  pwd                         Shows Users: (instead of internal mountpoint).
  write notes.txt "Hello"     Save under Users: when selected.
  cat Users:notes.txt         Access by logical volume name without disk index.
  rmpart <disk> <part>        Remove *data* partition if unmounted.
  mkpart <disk> <size_mb>      Re-create a data partition in the free space,
                              after first using rmpart to free that region.
  bootime [details]           Existing boot timings; history is saved in
                              Users when formatted and writable.

Partition 1 is ALREADY partitioned but initially unformatted. Partitioning and
formatting are different operations: to change its partition layout, unmount
it if needed, remove it with rmpart and create a replacement with mkpart.
This intentionally does not require or allow changing partition 0.

Protection
----------
  - The boot partition cannot be formatted, mounted for user writes, or
    removed using the DevKernel shell commands.
  - mkmbr/mkgpt are blocked on the protected boot disk.
  - Raw diskwrite/disktest are blocked for the entire protected boot disk;
    formatting the second partition operates through the partition interface.
  - rmpart refuses to delete a currently mounted partition.
  - The updater never recreates or erases the existing disk image.
  - No new warning suppressions, no forced Git pushes, and four QEMU CPUs remain.

Limitations and safety
----------------------
  - The implementation protects operations invoked through DevKernel shell
    commands. It is not a hardware-enforced write-protect against arbitrary
    kernel code or other low-level writers.
  - This boots via BIOS Limine from an MBR FAT32 fixed disk, not UEFI. The
    kernel itself is an ELF binary and does not need to be an EFI program.
  - This release is for the x64 UpdateAndRun.bat QEMU launch path; it does
    not silently change the Cosmos CLI's independent default boot behaviour.
  - If the disk profile is unexpectedly different, the host REFUSES to update
    it rather than reinitialising the disk and risking user data.
  - A raw disk is a single file. For permanent user data, back up
    DevKernel-x64.img periodically; do not store the only copy on a fragile
    host volume. Never delete it to solve a boot failure without backing up.
  - NativeAOT compilation, BIOS boot and FAT32 filesystem behaviour must be
    verified by the actual Windows build and QEMU run; source checks are not
    a substitute for that.

Installation
------------
Put Cosmos-0-0-20.zip in Downloads and run UpdateAndRun.bat. On a successful
build, the new QEMU launcher assembles or refreshes the fixed boot disk, and
boots it from SATA. Existing run/commit functionality and separate debug
logging are preserved.
