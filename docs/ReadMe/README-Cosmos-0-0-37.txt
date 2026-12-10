Cosmos 0.0.37 — changed-files update after 0.0.36

Changes:
  tools/RunCosmos-Qemu.ps1
    x64 QEMU launcher now exposes Intel HD Audio hardware:
      -audiodev dsound,id=cosmosaudio
      -device intel-hda
      -device hda-duplex,audiodev=cosmosaudio
    Windows host audio is sent through DirectSound.
    ARM64 audio setup is unchanged.
    x64 persistent disk, BIOS boot, partition handling, 4 vCPUs, and serial log paths are unchanged.

Use:
  Copy Cosmos-0-0-37.zip to your usual Downloads directory.
  Run UpdateAndRun.bat. The updater will install and back up modified files.
  After the OS starts, run the 'audio' command and check device output.

Notes:
  Exposing QEMU audio hardware does not itself implement or validate a guest audio driver.
  The build and QEMU boot were not run in this environment.
  No kernel or filesystem changes are included in this release.
