# DevKernel shell navigation (Gen3 0.0.58)

Ported from Cosmospolitan's per-session line history and framebuffer scrollback,
adapted to Gen3's current console colour APIs and bounded ring storage.

- Up/Down: recall older/newer commands; Down beyond the newest restores the original typing.
- Left/Right, Home/End: move within the command, including wrapped lines.
- Backspace/Delete: delete characters before/under the caret; typing inserts.
- Page Up/Down: browse one screenful of local output; editing returns to the live prompt.
- Enter executes the entire input; editing a recalled command does not mutate the original.
- Each session retains up to 128 nonblank commands (adjacent duplicates omitted).
  Ordinary Console.ReadLine input is not recorded. History is RAM-only.
- Local scrollback retains up to 512 rows, bounded to 65,536 cells per screen;
  colours are retained. Clear, resize and font changes reset scrollback.
- Shell input is limited to the smaller of 4096 characters or the editable screen
  capacity (one row reserved for the prompt and a cell for the caret).
  Remote terminal resize during editing is not a reflow operation.
- `unmount <mountpoint>` is an alias for `umount <mountpoint>`. Both flush and detach
  the filesystem via the existing handler. The persistent disk is not recreated.

## Manual QEMU acceptance

1. Run `help`, then `mounts`, then `lsdisk`.
2. Up twice recalls `mounts`; Down twice restores a blank prompt.
3. Begin typing `hel`, press Up then Down; verify the draft remains `hel`.
   Add `p` and press Enter.
4. Type `heop`, Left twice, Delete, type `l`; verify `help`, then Enter.
5. Type a line longer than one display row; verify arrows, editing and recall across
   the wrap. Clear it with Home/Delete or Backspace rather than executing it.
6. Run help repeatedly until output scrolls. Type a draft, press Page Up twice and
   Page Down twice. Verify historical colours and the unchanged draft. Press Page Up
   again, then type; verify the editor returns to live output.
7. Switch virtual consoles (Alt+F1/F2); verify independent histories and scrollback.
8. Run `mounts`, note the command disk's mount point, then `unmount <mountpoint>`.
   Verify it disappears from `mounts`. Remount using the disk and partition indices
   from `lsdisk` and `lspart`; verify the files remain.

The host-side NUnit tests cover history boundaries, draft restore, ring wrap,
colour retention and viewport anchoring. Actual keyboard/framebuffer verification
requires booting the new ISO.

## Dedicated keyboard navigation

The original scan-code path discarded the distinction between the PS/2
extended navigation cluster and the numeric keypad. USB and virtio also
aliased the two. Num Lock could consequently turn a dedicated arrow or
page key into a keypad digit. The drivers now translate the dedicated
navigation cluster to reserved internal scan codes 0x62–0x6B. Every layout
recognizes them independently of Num Lock. The numeric keypad retains its
existing behavior; PS/2 fake extended shifts are ignored. This extends
the existing private right-Alt and keypad-divide coding convention also
used in Cosmospolitan.

The local-only `keydiag` command prints decoded key names, character codes,
modifiers and Num Lock for ordinary key events. Escape returns to the shell.
Test with Num Lock both on and off: arrows should report UpArrow/DownArrow/
LeftArrow/RightArrow, and page keys PageUp/PageDown, all with U+0000.
With Num Lock enabled, keypad 8 should still report Num8 and U+0038.
Exit diagnostics before testing actual history and scrollback using the
acceptance steps above. History is session-local and not persisted on reboot.
This combined update installs history and scrollback alongside the keyboard
fix. The persistent command disk and ELF loader are unchanged. The framebuffer
uses the checkout’s HAL CpuControl and KernelSpinLock, and existing case-insensitive
mount handling is preserved. Keypad divide also has a dedicated scan code (0x61).
