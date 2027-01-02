# Testing

NativeAOT-Patcher has two complementary testing layers: **unit tests** that run in the host process, for the build-time toolchain (patcher, scanner, analyzer) and for kernel library logic that needs no hardware, and **kernel integration tests** that run compiled kernel images inside QEMU and report results over a binary UART protocol.

---

## Unit Tests

Unit tests live in the `tests/Cosmos.Tests.*` projects (xunit) and in `tests/Cosmos.Kernel.Tests.System` (NUnit), and are run with the standard .NET test runner. They do not require QEMU or any special infrastructure. CI runs each of them as its own job of the `.NET Tests` workflow (`.github/workflows/dotnet.yml`) on every push and pull request.

### Running Unit Tests

```bash
dotnet test tests/Cosmos.Tests.Patcher            # one toolchain project
dotnet test tests/Cosmos.Kernel.Tests.System      # the kernel library tests
```

### Test Projects

- **Cosmos.Tests.Build.Asm**: Verifies the assembly build task runs via clang.
  - `Test1`
- **Cosmos.Tests.Build.Analyzer.Patcher**: Validates that code does not contain plug architecture errors.
  - `Test_AnalyzeAccessedMember`
  - `Test_MethodNotImplemented`
  - `Test_StaticConstructorTooManyParameters`
  - `Test_StaticConstructorNotImplemented`
- **Cosmos.Tests.Scanner**: Validates that all required plugs are detected correctly.
  - `LoadPlugMethods_ShouldReturnPublicStaticMethods`
  - `LoadPlugMethods_ShouldReturnEmpty_WhenNoMethodsExist`
  - `LoadPlugMethods_ShouldContainAddMethod_WhenPlugged`
  - `LoadPlugs_ShouldFindPluggedClasses`
  - `LoadPlugs_ShouldIgnoreClassesWithoutPlugAttribute`
  - `LoadPlugs_ShouldHandleOptionalPlugs`
  - `FindPluggedAssemblies_ShouldReturnMatchingAssemblies`
  - `FindPluggedAssembliesWithPlugs_ListsThePlugAssembliesOfEachTarget`
- **Cosmos.Tests.SourceGenerators**: Runs `CosmosEntryPointGenerator` and `DriverManifestGenerator` on in-memory compilations and checks the generated entry point, the driver manifest and the `COSMOSGEN` diagnostics exactly; `FeatureParityTests` keeps `DriverFeature`, `KernelFeatures` and the test stubs in step, `ReferencedDriverTests` covers drivers from referenced assemblies, public and under an `InternalsVisibleTo` grant, `VisualBasicTests` checks the Visual Basic files a Visual Basic kernel gets, and `CachingTests` checks that adding a driver leaves the entry point cached.
- **Cosmos.Tests.Patcher**: Ensures that plugs are applied successfully to target methods and types.
  - `PatchAssembly_ShouldSkipWhenNoMatchingPlugs`
  - `PatchObjectWithAThis_ShouldPlugInstanceCorrectly`
  - `PatchConstructor_ShouldPlugCtorCorrectly`
  - `PatchProperty_ShouldPlugProperty`
  - `PatchType_ShouldReplaceAllMethodsCorrectly`
  - `PatchType_ShouldPlugAssembly`
  - `AddMethod_BehaviorBeforeAndAfterPlug`
- **Cosmos.Kernel.Tests.System**: Exercises `Cosmos.Kernel.System` logic that needs no hardware, in the host process (`TcpConnection` receive buffer, `Address` identity and formatting, the WAV reading of `WaveHeader`, `MemoryAudioStream` and `WaveAudioStream`, the last one over an in-memory `IVfsFileHandle`, the square wave `ToneAudioStream` generates for `Console.Beep`, the DEFLATE, zlib and gzip decoding of `ZLibInflater` and its `Crc32`, checked against the host's own zlib, and the Brotli decoding of `BrotliDecompressor`, on streams the host's own Brotli library wrote, decoded back to their payload whole and compared with that library's decoder once cut short or damaged, with the static dictionary checked against the size and CRC-32 that RFC 7932 states). One nested fixture per member under test, holding an `InternalsVisibleTo` grant from the library.
  - `AppendToData.WhenBothData_AndOtherAreEmpty_DataIsEmpty`
  - `AppendToData.WhenDataIsNotEmpty_AndOtherIsEmpty_DataDoesNotChange`
  - `AppendToData.WhenDataIsNotEmpty_AndOtherIsNotEmpty_OtherIsAppendedToData`
  - `AppendToData.WhenPartOfDataWasRead_AndOtherIsAppended_TheUnreadDataIsKept`
  - `AppendToData.WhenPartOfDataWasRead_AndOtherOutgrowsTheBuffer_TheUnreadDataIsKept`
  - `AppendToData.WhenAllDataWasRead_AndOtherIsAppended_OnlyOtherIsKept`
  - `AdvanceDataOffset.WhenAdvancingByZero_NoChangesAreMade`
  - `AdvanceDataOffset.WhenAdvancingByOneAndLengthIsTwo_OnlyLastElementRemains`
  - `AdvanceDataOffset.WhenAdvancingByTwoAndLengthIsTwo_DataLengthIsZero`
  - `Constructors.GivenPackedValue_SplitsItMostSignificantOctetFirst`
  - `Constructors.GivenBufferAndOffset_ReadsFourBytesFromTheOffset`
  - `Constructors.GivenSpanOfWrongLength_Throws`
  - `Id.GivenOctets_PacksThemMostSignificantFirst`
  - `Equality.GivenTheSameOctets_TwoInstancesAreEqualAndHashAlike`
  - `Equality.GivenDifferentOctets_TwoInstancesAreNotEqual`
  - `Equality.GivenNull_IsNotEqual`
  - `CompareTo.GivenTwoAddresses_OrdersByPackedValue`
  - `CompareTo.GivenNull_OrdersAfterIt`
  - `Formatting.GivenAddress_WritesDottedDecimal`
  - `IsBroadcastAddress.GivenAllOnes_IsTrue`
  - `IsBroadcastAddress.GivenAnyOtherAddress_IsFalse`
- **Cosmos.Tests.NativeWrapper**: Contains runtime assets; no unit tests.
- **Cosmos.Tests.NativeLibrary**: Provides native code used in tests; no unit tests.

---

## Kernel Integration Tests

Kernel integration tests compile a real NativeAOT kernel, boot it in QEMU, and communicate results back to the host over a binary UART protocol. These tests exercise the full build and runtime pipeline.

### Test Suites

| Suite | Tests | Description |
|-------|-------|-------------|
| **HelloWorld** | 3 | Basic arithmetic, boolean logic, integer comparison |
| **Memory** | 78 | Boxing/unboxing, struct equality, memory allocation, collections, memory copy, address translation, the page allocator's counts by type |
| **Drivers** | 67 per cell | Driver kit over the synthetic bus: manifest, arbitration, publish, interrupts, deferred work, teardown, children, a display reaching the display manager, a block device reaching the storage manager and taking its mounts along when it is retracted; on x64, the PCI host and the E1000E driver on q35's default NIC, every PCI function with an interrupt pin on an I/O APIC input from 16 up and, on the usb-kbd-ehci-nic cell, one line shared by the EHCI and E1000E drivers; on the usb-kbd cell, the xHCI driver and the USB keyboard driver on a usb-kbd plugged in at boot, declined first by the suite's own driver, with a key injected over QMP, then unplugged and replugged; on the usb-kbd-ehci, usb-kbd-ehci-nic, usb-kbd-ohci, usb-kbd-ehci-ohci and usb-kbd-ohci-hub cells, the EHCI and OHCI drivers and the USB keyboard driver on the same keyboard, on a usb-ehci, on a pci-ohci, on an ICH9 EHCI that hands the full-speed keyboard to its pci-ohci companion, and behind a usb-hub on a pci-ohci; on the usb-mouse cell, the USB mouse driver on a usb-mouse plugged in at boot, with pointer events injected over QMP; on x64, the 8042 driver and the PS/2 keyboard and mouse drivers on q35's built-in controller, with a key and pointer events injected over QMP; on the virtio-blk-pci and virtio-blk-mmio cells, the virtio-blk driver on the cell's disk; on virtio-blk-pci, the PCI Express root port driver on the port the disk sits behind, with the disk pulled out and plugged back in |
| **Pci** | 9 | The driver kit's PCI host node, its configuration mechanism and the function nodes it publishes, read through `DriverDiagnostics`, the host's `PciHostAccess` and the nodes' `PciAccess`, checked against a raw scan of the host's buses, and the functions without a driver kept off their legacy line |
| **Virtio** | 14 per cell | The virtio drivers over the driver kit on both transports and with ACPI off: the net, input and block nodes bound, the interface consumed with its link, MAC and interrupt mode per cell, the disk registered, and the PCI function or the MMIO slot bound by its transport driver |
| **Graphic** | 30 | The 2D canvas, fonts and images on every cell; the console's colours outside the sixteen console colours; the display manager and the primary display per cell; the virtio-gpu display driver on the virtio-gpu cells; the VMware SVGA II adapter through its facets and its SVGA3D FIFO wire tests on vmware-svga |
| **Audio** | 22 per cell | The audio stack on two cells, `bare` and `hda`: the Intel HD Audio driver bound to QEMU's `intel-hda`, the output it publishes and the audio manager listing it, the format contract, the stream engine draining the ring and its completion interrupt where the line connects, and the player and background playback running a stream to completion, stopping one early and playing a WAV file from memory, and `Console.Beep` playing its tone through the output and returning at once when the output is busy; on bare, a manager with no output that refuses to play and a `Console.Beep` that returns at once; on both, `Console.Beep` refusing the arguments Windows refuses |
| **Storage** | 84 per cell | The storage manager and the block devices behind it on seven profiles, `ahci`, `nvme`, `usb`, `usb-ehci`, `usb-ohci`, `virtio-blk-pci` and `virtio-blk-mmio` (arm64), each combined with the `acpi-off` modifier on x64 (12 cells) and with `gicv2`, `gicv3` and `acpi-off` on arm64 (42 cells): the disk the kit's `AhciDriver`, `NvmeDriver`, `UsbMassStorageDriver` or `VirtioBlkDriver` published, under the same block I/O, partition table, partition lifecycle and reboot assertions; on x64 the boot CD the kit's `AhciDriver` publishes beside it; the kit's view of the disk in `DriverDiagnostics` on every cell; the NVMe interrupt mode per cell; USB hot-plug on the usb cells and PCI Express hot-plug on the virtio-blk-pci cells |
| **Random** | 16 | The kernel CSPRNG: BLAKE2s and ChaCha20 known-answer tests, fast key erasure, the RDSEED/RDRAND and RNDRRS/RNDR detection, seeding, and `RandomNumberGenerator`, `GetInt32` and `Guid.NewGuid` on top, across a reseed and from two threads |
| **Iso9660** | 51 | The ISO 9660 driver over two images xorriso builds at compile time from the suite's fixture trees: mounting on CD and disk geometries and the refusals of a zeroed, corrupt or short device, Rock Ridge names, attributes, stamps, symbolic links, continuation areas and relocated directories, plain level 1 names matched without case, reads whole, chunked, seeked and line by line, the read-only mount through `System.IO` (`IOException`) and `VfsManager` (`false`), unmount and remount; on x64 the boot CD itself, the ATAPI drive the kit's `AhciDriver` publishes, mounted and read back with the files the suite ships on it through `isoFiles/` and `CosmosIsoFile` |

#### HelloWorld Tests

- `Test_BasicArithmetic`: Addition (2+2=4)
- `Test_BooleanLogic`: True/False assertions
- `Test_IntegerComparison`: Equality and comparison operators

#### Memory Tests

**Boxing/Unboxing (11 tests):**
- `Boxing_Char`, `Boxing_Int32`, `Boxing_Byte`, `Boxing_Long`
- `Boxing_Nullable`, `Boxing_Interface`, `Boxing_CustomStruct`
- `Boxing_ArrayCopy`, `Boxing_Enum`, `Boxing_ValueTuple`, `Boxing_NullInterface`

**Struct equality (3 tests):** the inherited `ValueType.Equals`/`GetHashCode` and `EqualityComparer<T>.Default` on a struct compared byte by byte, on a `record struct` with a reference field (its own generated `Equals`), and on a plain struct with a reference field, which CoreLib compares field by field through the ILC-injected `__GetFieldHelper` and `RhBoxAny`
- `StructEquals_BitwiseFields`, `StructEquals_RecordStructReferenceField`, `StructEquals_ReferenceField`

**Memory Allocation (8 tests):**
- `Memory_CharArray`, `Memory_StringAllocation`, `Memory_IntArray`
- `Memory_StringConcat`, `Memory_StringBuilder`
- `Memory_ZeroLengthArray`, `Memory_EmptyString`, `Memory_LargeAllocation`

**Generic Collections - List (14 tests):**
- `Collections_ListInt`, `Collections_ListString`, `Collections_ListByte`
- `Collections_ListLong`, `Collections_ListStruct`
- `Collections_ListContains`, `Collections_ListIndexOf`, `Collections_ListRemoveAt`
- `Collections_ListInsert`, `Collections_ListRemove`, `Collections_ListClear`
- `Collections_ListToArray`, `Collections_ListForeach`, `Collections_ListEmpty`

**Generic Collections - Dictionary (9 tests):**
- `Collections_DictCustomComparer`, `Collections_DictAddGet`, `Collections_DictIndexer`
- `Collections_DictContains`, `Collections_DictRemove`, `Collections_DictClear`
- `Collections_DictTryGetValue`, `Collections_DictKeysValues`, `Collections_DictEmpty`

**Generic Collections - IEnumerable (1 test):**
- `Collections_IEnumerable`

**Memory Copy / SIMD (15 tests):**
- `MemCopy_8Bytes`, `MemCopy_16Bytes`, `MemCopy_24Bytes`, `MemCopy_32Bytes`
- `MemCopy_48Bytes`, `MemCopy_64Bytes`, `MemCopy_80Bytes`, `MemCopy_128Bytes`
- `MemCopy_256Bytes`, `MemCopy_264Bytes`
- `MemSet_64Bytes`, `MemMove_Overlap`, `MemMove_Overlap_DestBeforeSrc`
- `MemCopy_0Bytes`, `MemCopy_1Byte`

**Array.Copy (5 tests):**
- `ArrayCopy_IntArray`, `ArrayCopy_ByteArray`, `ArrayCopy_LargeArray`
- `ArrayCopy_ZeroLength`, `ArrayCopy_Overlap`

**Garbage Collection (22 tests):**
- `GC_IsEnabled`, `GC_GetStats`, `GC_CollectBasic`, `GC_StatsIncrement`
- `GC_ExactCollectionCount`, `GC_ObjectSurvival`, `GC_StringSurvival`
- `GC_ArraySurvival`, `GC_ListSurvival`, `GC_UnreachableExactCount`
- `GC_ObjectGraphSurvival`, `GC_MixedTypeSurvival`, `GC_AllocAfterCollect`
- `GC_WeakReference`, `GC_LargeAllocCollect`, `GC_StructArraySurvival`
- `GC_DictSurvival`, `GC_PageAccounting`, `GC_DependentHandle`
- `GC_DependentHandleCleanup`, `GC_HandleStoreIntegrity`, `GC_PinnedHeapReuse`

#### Drivers Tests

The suite is two projects. `tests/Kernels/Cosmos.Kernel.Tests.Drivers` is the kernel: the harness (`Kernel.cs` and its two consumers, `TestKeyboardConsumer` and `TestPointerConsumer`) with an `InternalsVisibleTo` grant from `Cosmos.Kernel.HAL`, which it spends on its consumers and, in the hardware groups, on reaching the shipped drivers' states through `DriverEngine.Nodes`: `TestKeyboardConsumer` derives from the internal `KeyboardConsumer` and `TestPointerConsumer` from the internal `PointerConsumer`, and both are installed through the internal `DeviceRegistry.SetConsumer` in `BeforeRun`, replacing the ring's own keyboard and pointer consumers for the run, which is the one-consumer-per-kind rule at work. `tests/Kernels/Cosmos.Kernel.Tests.Drivers.Library` holds every `[Driver]` class the suite drives and the state and identity types they need: a driver assembly (`<CosmosDriverAssembly>true</CosmosDriverAssembly>`, listed in `CosmosDriverAssemblyNames`) with no grant from any project, written over the public seam only, so its compiling is the proof that a third party can write each of those drivers. The kernel references the library, runs on nine cells on each architecture: `bare`, `usb-kbd` (a qemu-xhci controller with a usb-kbd plugged in at boot), `usb-kbd-ehci` (the same keyboard on a usb-ehci), on x64 `usb-kbd-ehci-nic` (that EHCI next to q35's default e1000e), `usb-kbd-ohci` (on a pci-ohci), `usb-kbd-ehci-ohci` (an ICH9 EHCI with a pci-ohci companion over its ports and a `usb_version=1` keyboard, which the EHCI hands to the companion), `usb-kbd-ohci-hub` (a pci-ohci with a usb-hub on root port 1 and the keyboard behind it), `usb-mouse` (the xHCI with a usb-mouse), `virtio-blk-pci` (a virtio-blk disk behind a PCI Express root port) and, on arm64, `virtio-blk-mmio` (the same disk in the virt machine's window); it drives the library's drivers through the synthetic bus with no hardware behind any node and the shipped drivers on what each cell carries (the Hardware, USB host, USB keyboard, PCI lines, USB mouse, PS/2, virtio-blk and PCI Express root port groups below), and waits for the kit through `SyntheticBus.WaitForQueuedJobs`. It builds with `CosmosEnableFat` off and with one `CosmosDriverExclude` and one `CosmosDriverInclude` item naming the library's types, so the manifest policy is under test too. Every assertion reads `DriverDiagnostics` or the suite's own drivers and consumer, never the serial log.

The five EHCI and OHCI cells (four on arm64, which has no `usb-kbd-ehci-nic`) are the profile catalog's `usbController` field at work: `xhci` (the default, `qemu-xhci`), `ehci` (`usb-ehci`), `ohci` (`pci-ohci` with six root ports) or `ehci-ohci` (`ich9-usb-ehci1` with a `pci-ohci` companion over its six ports), with `usbDeviceVersion` set to 1 on the companion cell so that QEMU's keyboard presents the full-speed descriptor set alone, and `usbHub` putting a usb-hub on root port 1 with the keyboard behind it, which the launcher and the catalog accept on the two OHCI models alone, QEMU's hub being full speed. On the three models other than the xHCI the launcher pins every device to a root port (the keyboard 1, the mouse 2, sticks from 3), since QEMU would otherwise insert a hub of its own on the last free port, and four of the five profiles name `nic: none`, so that each controller is tested with its legacy line to itself. `usb-kbd-ehci-nic` leaves q35's default e1000e in, whose INTA# reaches the same I/O APIC input as the INTD# of the EHCI beside it, so that two drivers share one line. `cosmos run --usb-controller <xhci|ehci|ohci|ehci-ohci>` is the same choice for a kernel launched by hand, taken only when a USB device is attached.

Manifest order for the library's drivers follows the referenced-assembly rule: the generator sorts them by assembly name and then by full type name, both ordinal, after the kernel's own drivers. `Manifest_Order_ReferencedByTypeName` asserts that `TieFirstDriver` precedes `TieSecondDriver` on that rule alone (`F` sorts before `S`); where the two are declared plays no part. `Interrupt_WorkItemDeferredToWorker` proves deferral without asking the engine where it ran: the handler notes the work item's run count as it returns, with interrupts still disabled, so an unchanged count means the item did not run inside `RaiseInterrupt`, and the run seen after `WaitForQueuedJobs` is the worker's.

**Manifest (6 tests):**
- `Manifest_HighPriorityDriver_Present`, `Manifest_FatFeatureDriver_Absent`, `Manifest_ExcludedDriver_Absent`
- `Manifest_OptInDriver_Present`, `Manifest_OptOutDriver_Absent`, `Manifest_Order_ReferencedByTypeName`

**Engine (2 tests):**
- `Engine_Started_WithWorker`, `BootPath_NodeFromConstructor_Bound`

**Arbitration (5 tests):**
- `Arbitration_ByPriority`, `Arbitration_BySpecificity`, `Arbitration_TieByManifestOrder`
- `Decline_UnwindsResources`, `ThrowingProbe_RecordedAsFailed`

**Keyboard device (7 tests):**
- `Publish_ReachesConsumer`, `WindowAndDma_Contents`
- `Interrupt_HandlerReadsWindow_ReportsKey`, `Interrupt_WorkItemDeferredToWorker`, `Interrupt_MaskUnmask`
- `Periodic_FiresAtLeastThreeTimes`, `BlockingHandler_FaultRecorded`

**Display (1 test):**
- `Publish_Display_ReachesDisplayManager`: the library's `DisplayDriver` publishes a `DisplayState`, a display in one fixed 64x32 mode with no framebuffer; `DisplayManager.Count` grows by one, the display is found by its node path in `DriverDiagnostics` with `IsConsumed`, reports the driver's mode, is the primary (a driver display beats the firmware one) and yields the state as a facet but no `IDisplayModes`; after the retraction it has left the manager and the published list, has no facet, and the primary is the firmware display again, or none

**Block device (3 tests):**
- `Publish_Block_ReachesStorageManager`: the library's `BlockDriver` publishes a `BlockState`, a blank 64-block disk named `synthetic-block` over a byte array; `StorageManager.DeviceCount` grows by one, `Devices` holds the state, `GetPartitions` finds nothing on it, it is the primary when nothing else was registered, and `DriverDiagnostics` lists it under its node as a consumed, not withdrawn block device named by the driver; after the retraction the count, the list and the primary are what they were, the published entry is gone, and the driver recorded one probe and one detach. The UART carries `[StorageManager] synthetic-block registered by BlockDriver (primary)` and `[StorageManager] synthetic-block unregistered (no primary)`, read from the log, not asserted
- `Retract_Block_DetachesMountBeforeUnlisting`: the test publishes the synthetic disk, formats it as one FAT volume with no partition table, has `StorageManager.RescanPartitions` find its whole-disk partition and mounts that partition at `/synthetic`. It then sets the state's `NameRead` hook and retracts the node. The storage manager reads the disk's name for its `unregistered` line, so the hook runs on the kit worker inside the teardown: each time it finds the disk out of `StorageManager.Devices`, it counts the read and records whether `VfsManager.Mounts` still holds the mount. The test asserts that the hook saw the disk out of the list at least once and never with the mount still there, then that the mount and the partition are gone
- `Retract_Block_RefusesMountInProgress`: a disk published and formatted the same way, and not mounted. The state's `BlockRead` hook retracts the node on the first read and returns once the teardown is over; that read is the FAT driver's read of the boot sector inside `VfsManager.TryMount`, after the VFS found the partition registered and before it adds the mount. The test asserts that the read happened, that the disk left `Devices`, that `TryMount` returned `false` and that no mount sits at `/synthetic`

**Retract (3 tests):**
- `Retract_DetachOrderAndAccounting`, `Retract_DriverThreadExited`, `Retract_SinkReportDiscarded`

**Children (3 tests):**
- `Children_PublishedFromProbe`, `UnmatchedNode_UnboundWithNoOffers`, `Children_RetractedWithParent`

**Diagnostics (1 test):**
- `DriverDiagnostics_OutOfRange_ReturnsFalse`

**Hardware (5 tests):**
- `Hardware_PciHost_Bound`, `Hardware_E1000E_NodeBound`, `Hardware_E1000E_DeviceConsumed`
- `Hardware_E1000E_LinkUp`, `Hardware_E1000E_Transmit`

The hardware group runs the shipped drivers on real (emulated) hardware without a profile of its own: QEMU's q35 adds a default e1000e whenever a cell passes no `-netdev`, so the suite's bare x64 cell already carries the controller, while virt's default NIC is a virtio-net-pci function that the kit's `VirtioNetDriver` binds, so the four E1000E tests skip on arm64 with `no e1000e on this machine`, and on the four EHCI and OHCI cells whose profiles name `nic: none` they skip on x64 too. Their gate is a `DriverDiagnostics` node with `BusName` `pci` whose `Description` starts with `8086:10d3`. `Hardware_PciHost_Bound` is unconditional: a `platform` node whose description contains `pci-host-` is `Bound` by `PciHostDriver`. `Hardware_E1000E_NodeBound` reads that the function is `Bound` by `E1000EDriver` with one published device and at least seven held resources (the register window, the four DMA buffers, the drain work item and its periodic registration, plus the interrupt handle when the line connected); `Hardware_E1000E_DeviceConsumed` finds a published device of kind `Network` at that node path with `IsConsumed` true and a non-zero `NetworkManager.MacAddress`; `Hardware_E1000E_LinkUp` polls `NetworkManager.LinkUp` for up to 2 s; and `Hardware_E1000E_Transmit` spends the kernel's HAL grant on reaching the node's `E1000EState` through `DriverEngine.Nodes`, sends a 60-byte broadcast frame through `NetworkManager.Send` and asserts `FramesTransmitted` grew.

**USB host (3 tests):**
- `Usb_XhciHost_Bound`, `Usb_EhciHost_Bound`, `Usb_OhciHost_Bound`

One per shipped host driver, each running on the cells whose bus carries its function and skipping elsewhere with `no xHCI controller on this cell`, `no EHCI controller on this cell` or `no OHCI controller on this cell`: the xHCI test on usb-kbd and usb-mouse, the EHCI test on usb-kbd-ehci, usb-kbd-ehci-nic and usb-kbd-ehci-ohci, the OHCI test on usb-kbd-ohci, usb-kbd-ohci-hub and usb-kbd-ehci-ohci, the one cell with two controllers. The gate is a `DriverDiagnostics` node with `BusName` `pci` whose `Description` contains `class 0c.03.30`, `class 0c.03.20` or `class 0c.03.10`, the xHCI, EHCI or OHCI function, found in `BeforeRun` whatever its state, so a probe that failed is a failed test rather than a skip. Each test reads that the function is `Bound` by its driver with a held resource, and through the HAL grant that its state (`XhciState`, `EhciState` or `OhciState`) runs the hot-plug thread and takes its events from an interrupt or polls, never both or neither; the EHCI and OHCI are INTx-only functions, so on the x64 cells shaped for them the interrupt must be the path in use, while on arm64, which routes no legacy line, they poll. The bus ordinal follows bind order: the xHCI and a lone EHCI or OHCI are bus 1 with at least one device, the keyboard or the mouse plugged in at boot, whose node sits under the controller's. On usb-kbd-ehci-ohci the EHCI, bound first, is bus 1 with no child and no device and `CompanionPortsReleased` at least 1, the full-speed keyboard having gone to the companion through the port owner bit, and the OHCI, bound second, is bus 2 with the keyboard; on usb-kbd-ohci-hub the OHCI's bus holds at least two devices, the hub and the keyboard behind it, whose node sits under the hub's node, bound by `UsbHubDriver`, which sits under the controller's.

**USB keyboard (6 tests):**
- `Usb_Keyboard_BoundAfterDecline`, `Usb_Keyboard_SetLedsRoundTrip`, `Usb_Keyboard_KeyInjected`
- `Usb_Keyboard_Unplug_RetractsNode`, `Usb_Keyboard_Replug_PublishesAgain`, `Usb_Keyboard_Replug_SetLeds`

They run on the usb-kbd cells, six on x64 and five on arm64, whichever host the keyboard hangs off, and skip with `no USB host controller on this cell` on the cells without a controller and with `no USB keyboard on this cell` on usb-mouse. The gate is a `usb` node whose `Description` ends with `class 03.01.01`, the HID boot keyboard interface, with a host function node above it, found in `BeforeRun`, which sees every device present at boot since the host probes scan the root ports at the driver stage (on the hub cell the keyboard is one offer deeper, published by the hub's probe, and is waited for): `usb:1-5:0` on the xHCI (QEMU's xHCI numbers its USB 3 ports 1 to 4 and its USB 2 ports 5 to 8), `usb:1-1:0` on a lone EHCI or OHCI, which number their ports from 1, `usb:2-1:0` on the companion cell, where the keyboard is the OHCI's, and `usb:1-1.1:0` behind the hub. The host's state is read through the suite's `UsbHostView`, the same five members (`HotPlugRunning`, `HasInterrupt`, `IsPolling`, `Bus`, `PipesClosed`) off whichever of the three state types holds the node. `Usb_Keyboard_BoundAfterDecline` is the decline-after-open proof: the library's `UsbDeclineDriver` matches the same interface triplet at priority 1, opens the keyboard's interrupt pipe in its probe and declines with `declined after opening a pipe`, so the node's first offer is declined with `ReleasedResourceCount` 1, the pipe the kit closed, and the second is the shipped `UsbKeyboardDriver`, bound with one published device, the keyboard `usb-keyboard` consumed by the ring's manager. `Usb_Keyboard_SetLedsRoundTrip` calls `SetLeds` on the `UsbKeyboardState` and reads `LastLedReport` 0x03 and `LastLedStatus` `Success` back. `Usb_Keyboard_KeyInjected` asks the engine for `key-press a` and waits, in 50 ms polls for up to 8 s, for two reports from the USB keyboard in the suite's consumer, make 0x1E then its release, with the driver's `KeyEvents` up by two: the one test that runs an interrupt pipe completion on every host, which the EHCI's periodic schedule and the OHCI's done queue get from no other cell. It then asks for `key-press kp_divide` and reads the make and the release of 0x61 the same way: the driver reports the keypad divide under that code, since the one the key would have in set 1 is the slash key's 0x35. `Usb_Keyboard_Unplug_RetractsNode` asks the engine for `usb-kbd-unplug` and waits, in 50 ms polls for up to 8 s, for the node to leave the tree and the bus to release its device: the node is `Retracted`, its binding `IsDetaching`, the published device gone, the node count, the device count and the parent's `ChildCount` (the host's node, or the hub's on the hub cell) down by one, the suite's consumer's `WithdrawnCount` up by one and the host's `PipesClosed` at least one. `Usb_Keyboard_Replug_PublishesAgain` asks for `usb-kbd-plug` and waits for a new, bound keyboard node, declined by `UsbDeclineDriver` again and published to the suite's consumer this time: on the xHCI QEMU picks the next free port, so the node is `usb:1-6:0`, while on the EHCI and OHCI the engine pins the port the keyboard left, so the path is the one it had, and either is logged, `[DriversTests] replugged keyboard at usb:1-6:0`, not asserted; `Usb_Keyboard_Replug_SetLeds` writes an LED report through the fresh state. The engine's `[Monitor] usb-kbd-unplug: done` and `[Monitor] usb-kbd-plug: done` and the kit's `withdrew keyboard`, `retracted` and `usb 1-5: disconnected` (`usb 1-1: disconnected` on a lone EHCI or OHCI, `usb 2-1: disconnected` on the companion cell and `usb 1-1.1: disconnected` behind the hub) lines are read from the UART, not asserted; the counts per cell are under the PCI Express root port group below.

**PCI lines (2 tests):**
- `Pci_Lines_FollowTheFirmwareRouting`, `Pci_SharedLine_RunsBothHandlers`

On QEMU's q35 each PCI interrupt pin reaches two inputs of the I/O APIC: the one the firmware's `_PRT` names, 16 and up, and the ISA one the function's Interrupt Line register names, which the guest firmware turns on in the chipset's PIRQ routing registers. On a PC that uses its I/O APIC only the first delivers, so a kernel that trusted the register passed on QEMU and lost its USB devices on real machines ([#3430](https://github.com/CosmosOS/Cosmos/issues/3430)). The kernel's constructor therefore sets bit 7 of those eight registers before the driver stage, which turns the second input off, and every x64 cell of the suite takes its PCI line interrupts the way a PC delivers them. `Pci_Lines_FollowTheFirmwareRouting` reads that every function with an interrupt pin describes its line source as `line` and a number from 16; a function behind a root port is not in the `_PRT` and is followed through the port. `Pci_SharedLine_RunsBothHandlers` runs on usb-kbd-ehci-nic, where the EHCI's INTD# and the e1000e's INTA# reach one input: both drivers hold the line, and an LED write on the keyboard, whose completion only the EHCI signals, runs both handlers. The first skips on arm64 with `the platform routes no PCI line`; the second skips on every other cell, arm64's included, with `no EHCI next to an e1000e on this cell`.

**USB mouse (4 tests):**
- `Usb_Mouse_Bound`, `Usb_Mouse_MovementInjected`, `Usb_Mouse_ButtonInjected`, `Usb_Mouse_WheelInjected`

They run on the usb-mouse cell and skip with `no USB host controller on this cell` on the cells without a controller and with `no USB mouse on this cell` on the usb-kbd cells. The gate is a `usb` node whose `Description` ends with `class 03.01.02`, the HID boot mouse interface, `usb:1-5:0`, found in `BeforeRun` as the keyboard's is. `Usb_Mouse_Bound` reads that it is `Bound` by the shipped `UsbMouseDriver` on the first offer, under the controller's node, with no resources, no interrupts and one published device, the pointer `usb-mouse` consumed by the ring's mouse manager. The other three ask the engine for the PS/2 group's pointer events, which QEMU hands to its usb-mouse rather than q35's PS/2 mouse once the driver's pipe has polled it: `Usb_Mouse_MovementInjected` asks for `mouse-move 10 0` and waits, in 50 ms polls for up to 8 s, for the suite's pointer consumer to total 10 by 0 from `usb-mouse`, with no button and no wheel, and reads from the `UsbMouseState` through the HAL grant a forwarded report, no short report and a last report of 4 bytes, the boot part and QEMU's wheel byte; `Usb_Mouse_ButtonInjected` asks for `mouse-button left down` and `up` and reads the left button from `usb-mouse`, then none; `Usb_Mouse_WheelInjected` asks for `mouse-button wheel-down down` and `up` and reads a wheel total of +1, the ring's scroll down, which pins the driver's negation of the HID wheel.

**PS/2 (7 tests):**
- `Ps2_Controller_Bound`, `Ps2_Keyboard_Bound`, `Ps2_Keyboard_KeyInjected`, `Ps2_Keyboard_SetLedsRoundTrip`
- `Ps2_Mouse_Bound`, `Ps2_Mouse_MovementInjected`, `Ps2_Mouse_ButtonInjected`

They run on every x64 cell and skip on arm64 with `no 8042 on this cell`; `Ps2_Keyboard_KeyInjected` also skips on every usb-kbd cell with `a usb-kbd on this cell takes the host's keys`, since QEMU hands `send-key` to a USB keyboard when one is present, and `Ps2_Mouse_MovementInjected` and `Ps2_Mouse_ButtonInjected` skip on usb-mouse with `a usb-mouse on this cell takes the host's pointer events`, since QEMU hands pointer events to a USB mouse once it is polled. The gate is a `DriverDiagnostics` node with `BusName` `platform` whose `Description` contains `pnp0303`. `Ps2_Controller_Bound` reads that `platform:i8042@60` is `Bound` by `I8042Driver` with two resources, two interrupts, two children and four held resources, and through the HAL grant that its `I8042State` is dual channel and interrupt driven. `Ps2_Keyboard_Bound` and `Ps2_Mouse_Bound` read the `ps2:kbd` and `ps2:aux` nodes under it, bound by `Ps2KeyboardDriver` and `Ps2MouseDriver` with `ps2-keyboard` and `ps2-mouse` published and consumed, an MF2 keyboard and a wheel mouse. `Ps2_Keyboard_KeyInjected` asks the engine for `key-press a` and waits, in 50 ms polls for up to 8 s, for two reports in the suite's consumer: make 0x1E then its release, from the PS/2 keyboard. It then asks for `key-press kp_divide`, which the controller delivers as the slash key's 0x35 behind the 0xE0 prefix, and reads the make and the release of 0x61, the code the driver reports in its place. `Ps2_Keyboard_SetLedsRoundTrip` calls `SetLeds` on the `Ps2KeyboardState` and reads back the 0xED byte 0x06, acknowledged. `Ps2_Mouse_MovementInjected` asks for `mouse-move 10 0` and reads one relative report of 10 by 0 from `ps2-mouse` in the suite's pointer consumer; `Ps2_Mouse_ButtonInjected` asks for `mouse-button left down` and `up` and reads the left button in the buttons, then none. The engine's `[Monitor] key-press a: done`, `[Monitor] key-press kp_divide: done`, `[Monitor] mouse-move 10 0: done`, `[Monitor] mouse-button left down: done` and `[Monitor] mouse-button left up: done` are read from its output, not asserted.

**virtio-blk (6 tests):**
- `VirtioBlk_Bound`, `VirtioBlk_TransportMatchesCell`, `VirtioBlk_CapacityMatchesImage`
- `VirtioBlk_ReadWriteRoundTrip`, `VirtioBlk_FlushCompletes`, `VirtioBlk_InterruptOrPolled`

They run on the virtio-blk-pci and virtio-blk-mmio cells. The group skips on bare, the usb-kbd cells and usb-mouse with `no virtio-blk device on this cell`; the driver under test is the shipped `VirtioBlkDriver`, which this suite's library held first. The gate is a `DriverDiagnostics` node with `BusName` `virtio` whose `Description` starts with `type 2 `, and every body reads the node's `VirtioBlkState` through the HAL grant. `VirtioBlk_Bound` reads that the node is `Bound` by `VirtioBlkDriver` with one published device, consumed, not withdrawn and named after the state, which is `vblk0`, index 0, in `StorageManager.Devices`. `VirtioBlk_TransportMatchesCell` reads that the path starts with `virtio:pci:` when a virtio-blk function (`1af4:1001` or `1af4:1042`) is on the PCI bus and with `virtio:mmio:` otherwise, and that the parent is `Bound` by `VirtioPciTransportDriver` or `VirtioMmioTransportDriver` with one child. `VirtioBlk_CapacityMatchesImage` reads 524288 blocks of 512 bytes, the engine's 256 MiB image, writable, with at least one block per request. `VirtioBlk_ReadWriteRoundTrip` saves one block at LBA 200000 and the 130 blocks after it, writes a pattern over each, reads both back equal, then writes the saved contents back and reads them back equal; 130 blocks are 66560 bytes, more than the 65536 one request moves, so the chunking runs. `VirtioBlk_FlushCompletes` flushes and reads one more completed request when FLUSH was negotiated and none otherwise. `VirtioBlk_InterruptOrPolled` reads that the disk takes its completions from the queue interrupt or polls, never both or neither, and that the round trip raised the interrupt when one is connected; the mode is not pinned, since these cells carry no GIC modifier (the x64 disk and the arm64 MMIO disk interrupt, the arm64 PCI disk polls on the default GICv2). On arm64 the engine attaches the boot ISO through a virtio-scsi controller rather than `-cdrom`, which the virt machine turns into a virtio-blk function of its own, so the only virtio-blk device on a cell is the disk its profile attaches.

**PCI Express root port (3 tests):**
- `Pci_RootPort_Bound`, `Pci_HotPlug_Unplug_RetractsNode`, `Pci_HotPlug_Replug_PublishesAgain`

They run on the virtio-blk-pci cell, whose disk the engine puts behind a `pcie-root-port` of its own, and skip elsewhere with `no PCI Express root port on this cell`. The gate is a `pci` node whose `Description` starts with `1b36:000c`, QEMU's generic root port, and every body reads its `PcieRootPortState` through the HAL grant. `Pci_RootPort_Bound` reads that the port is `Bound` by `PcieRootPortDriver` with one child; that the slot is present and powered on, its thread running, its events taken from a message interrupt or a poll, never both or neither, behind a secondary bus; that the child is `Bound` by `VirtioPciTransportDriver` with the virtio node beneath it; that the child's memory resources lie inside the port's memory or prefetchable window, decoded from the port's own registers; and that the port's resource 0 is a memory window, the BAR0 holding its MSI-X table, and its resources 1 to 5 are `None`. `Pci_HotPlug_Unplug_RetractsNode` asks the engine for `pci-unplug 0` and waits, in 50 ms polls for up to 8 s, for the function node to leave the tree and the port to have handled the attention button: no child, one more removal, the slot empty and powered off. The function node is then `Retracted`, the node count down by two (the function and the virtio node beneath it), the published devices and the storage manager's disks down by one, and the port still `Bound` with one child less. `Pci_HotPlug_Replug_PublishesAgain` asks for `pci-plug 0` and waits for a function node at the same path, a new object, `Bound` by `VirtioPciTransportDriver` with its virtio node `Bound` by `VirtioBlkDriver`, the disk registered, one more arrival and the slot powered on; the node count is then back up by two, the slot present, the new function's memory resources inside the port's windows, which the kit placed since QEMU leaves a hot-added function's registers unassigned, and `vblk0` published and consumed. The port's `slot 1: attention button, 1 functions retracted, slot powered off` and `slot 1: device arrived, 1 functions published` and the engine's `[Monitor] pci-unplug 0: done` and `[Monitor] pci-plug 0: done` are read from the UART and the engine's output, not asserted. Per cell: on x64 bare 44 passed and 23 skipped, usb-kbd 50 and 17, usb-kbd-ehci 46 and 21, usb-kbd-ehci-nic 51 and 16, usb-kbd-ohci 46 and 21, usb-kbd-ehci-ohci 47 and 20, usb-kbd-ohci-hub 46 and 21, usb-mouse 47 and 20, virtio-blk-pci 53 and 14; on arm64 bare 32 and 35, usb-kbd 39 and 28, usb-kbd-ehci 39 and 28, usb-kbd-ohci 39 and 28, usb-kbd-ehci-ohci 40 and 27, usb-kbd-ohci-hub 39 and 28, usb-mouse 37 and 30, virtio-blk-pci 41 and 26, virtio-blk-mmio 38 and 29; 430 passed, 173 skipped and 0 failed out of 603 on x64, 344, 259 and 0 out of 603 on arm64.

#### Pci Tests

`tests/Kernels/Cosmos.Kernel.Tests.Pci` reads the driver kit's PCI support with nine tests on both architectures (arm64's EDK2 boot carries ACPI, so MCFG is present and the ECAM host node exists there). Four host tests are unconditional. `Host_PlatformNode_BoundByPciHostDriver`: a `platform` node whose description contains `pci-host-` is `Bound` with `DriverName` `PciHostDriver`. `Host_ConfigMechanism_MatchesCompatible`: the platform node that carries a `PciHostAccess`, found in `DriverEngine.Nodes` through the kernel's HAL grant, decodes at least one bus; compatible with `pci-host-legacy`, its mechanism is `PciConfigSpace.Ports`, 256 bytes per function, and its one resource is the port range at 0xCF8 of 8 ports; compatible with `pci-host-ecam-generic`, its mechanism is a `PciEcamConfigSpace`, 4096 bytes per function, and its one resource is a memory window of 1 MiB per bus the host maps; every function node on the host's segment and buses is reached through that same mechanism. `Host_PublishesPciNodes`: at least one `pci` node has the host's path as `ParentPath`, and every such node has `ResourceCount` 6 and an `InterruptCount` of its legacy line plus one source per described message: the node's `PciAccess` is read and the count checked against `1 + Math.Min(pci.MessageInterruptCount, PciHostAccess.MaxDescribedMessages)`, 32 at most, when `pci.IsMsiXCapable` and against 1 otherwise; the first source's `Describe()` starts with `line`, and on an MSI-X capable function the second's equals `message 0 of ` followed by the table size, compared ordinally. `Host_NodeCount_MatchesConfigSpaceScan`: a raw scan of every bus the host decodes through `PciHostAccess.ReadConfig16` and `ReadConfig8` (function 0 of devices 0 to 31, and functions 1 to 7 when the header type has the multi-function bit; a function is present when its vendor id reads neither 0xFFFF nor 0x0000) finds at least one function, and exactly as many as there are nodes with a `PciIdentity` on the host's segment and buses. Five configuration space tests run over the function nodes (a node with a `PciIdentity` and a `PciAccess`) and skip with `no PCI function node in the tree, the PCI host was not described or published nothing` when there is none. `ConfigSpace_VendorId_NotAllOnes`: `PciAccess.ReadConfig16(0x00)` is neither 0xFFFF nor 0x0000 and equals the identity's `VendorId`. `ConfigSpace_DeviceId_NotAllOnes`: `ReadConfig16(0x02)` is not 0xFFFF and equals `DeviceId`. `ConfigSpace_ClassCode_InRange`: the identity's `ClassCode` is at most 0x13 and `ReadConfig8(0x0B)` equals it. `ConfigSpace_VendorRead_StableAcrossCalls`: two reads of the vendor id through the node agree, and agree with the host's raw read of the same register. `ConfigSpace_UnboundFunction_OffItsLine`: at least one function node is `Unbound`, and every such node has the INTx disable bit (bit 10) of its Command register set, since a function without a driver has nobody to acknowledge it on a line it may share. Both default cells carry an MSI-X capable function (q35's e1000e, virt's virtio-net-pci) and functions without the capability (the host bridge), so the per-node formula covers every mix; the project suppresses `COSMOS0003`, since `DeviceNode`, `DeviceResource`, `PlatformIdentity`, `PciHostAccess`, `PciIdentity` and `PciAccess` are experimental.

#### Virtio Tests

`tests/Kernels/Cosmos.Kernel.Tests.Virtio` proves the virtio drivers in `Cosmos.Kernel.Drivers` over both transports with the same assertions. Its two profiles attach a virtio NIC, keyboard, mouse and block disk to every cell, and each runs with and without ACPI: `virtio-pci` and `virtio-pci+acpi-off` on x64 and arm64 (the arm64 cells launch with `gic-version=3`, since the ITS is what routes the function's MSI-X messages), `virtio-mmio` and `virtio-mmio+acpi-off` on arm64 alone, through the virt machine's virtio-mmio window (q35 has none); the arm64 acpi-off cells are the ones on which the bootloader hands over a device tree, so the ECAM host and the slots come from it there. Which transport a cell presents is a property of the profile, not of the architecture, so the same kernel serves every arm64 cell and detects the transport at run time: `BeforeRun` captures the virtio-net node (a `DriverDiagnostics` node with `BusName` `virtio` whose `Description` starts with `type 1 `), the virtio-input nodes (`type 18 `), the virtio-blk node (`type 2 `), and the PCI function node (`BusName` `pci`, `Description` starting with `1af4:1041` or `1af4:1000`), whose presence makes the cell a PCI cell. The kernel keeps a HAL grant for two purposes, reaching a node's binding state through `DriverEngine.Nodes` as the Drivers suite does and reading `PlatformHAL.Architecture` for the one cell whose interrupt mode depends on it, and suppresses `COSMOS0003`.

The fourteen tests: `Net_DriverBound` (the net node is `Bound` by `VirtioNetDriver`), `Net_TransportMatchesCell` (its `Path` starts with `virtio:pci:` on the PCI cell and `virtio:mmio:` otherwise), `Net_DeviceReady` (a published `Network` device at the node's path with `IsConsumed` true, `NetworkManager.DeviceCount` at least 1 and `NetworkManager.Ready`), `Net_LinkUp` (`NetworkManager.LinkUp`: QEMU's user backend reports the link up at once), `Net_MacAddressProgrammed` (`NetworkManager.MacAddress` not null and not all zero), `Net_InterruptModeMatchesCell` (the node's `VirtioNetState.HasInterrupt` true and `IsPolling` false on every cell but the arm64 PCI cell under acpi-off, where the ITS is not discovered and the driver polls, so the two flags read the other way there; MSI-X routes over PCI elsewhere, the GIC line over MMIO), `Input_KeyboardBound` and `Input_MouseBound` (a `type 18` node `Bound` by `VirtioInputDriver` whose published `Keyboard`, respectively `Pointer`, device is consumed), `Blk_DriverBound` (a `type 2` node `Bound` by `VirtioBlkDriver` whose published `Block` device is `vblk0`, consumed and not withdrawn, the storage manager's only disk) and `Blk_TransportMatchesCell` (its path names the cell's transport and, on the PCI cell, the virtio-blk function is `Bound` by `VirtioPciTransportDriver` with one child), then two per transport. On the PCI cell, `Pci_FunctionBoundByTransport` (the function node is `Bound` by `VirtioPciTransportDriver` with `ChildCount` 1) and `Pci_Version1Negotiated` (`VirtioNetState.Version1Negotiated`; QEMU's virtio-mmio is legacy by default, so the MMIO cell does not assert it), skipped elsewhere with `this cell presents virtio over MMIO`. On the MMIO cell, `Mmio_SlotBoundByTransport` (a `platform` node whose `Description` contains `virtio,mmio` is `Bound` by `VirtioMmioTransportDriver` with `ChildCount` 1, the assertion that catches a lost MMIO window) and `Mmio_AnyLayoutNegotiated` (`VirtioNetState.AnyLayoutNegotiated` on the legacy device, whose `any_layout` property QEMU defaults on), skipped elsewhere with `this cell presents virtio over PCI`. The Network suite's `virtio-net-pci` and `virtio-net-mmio` cells exercise the same driver's data path with no test change. Per cell, 12 passed and 2 skipped on each of x64's two cells (`24/28`) and on each of arm64's four (`48/56`).

#### Graphic Tests

`tests/Kernels/Cosmos.Kernel.Tests.Graphic` runs on three profiles, `bare`, `vmware-svga` (x64 only, the adapter is programmed through port I/O) and `virtio-gpu` (a virtio-gpu-pci added beside the machine's default adapter, on both architectures), and registers the same 30 tests on every cell: a cell-specific test runs where its device is and skips elsewhere, `no virtio-gpu device on this cell, needs the virtio-gpu profile` or `VMware SVGA II adapter not present, needs the vmware-svga profile`. The cell is read in `BeforeRun` from the device tree, never from the profile name or from which driver bound, so a display driver that failed to bind fails the suite instead of skipping it: a `pci` node whose `Description` starts with `15ad:0405` marks the vmware-svga cell, a `pci` node starting with `1af4:1050` or a `virtio` node starting with `type 16 ` marks the virtio-gpu cell, and neither marks bare. The suite reaches the driver states in `Cosmos.Kernel.Drivers` through the facets of `DisplayManager.Primary` and holds no grant; the project suppresses `COSMOS0003` for the facets.

The 2D tests (9), every cell: `PCScreenFont_ChangeFont`, `Bitmap_Basic`, `Png_Decode`, `Ttf_Render`, `ColorClass_Basic`, `Canvas_Basic`, `VirtualCanvas_Basic`, `Canvas_CopyPixels_Overlap`, `Canvas_Compositing` (exact blend values of `DrawImage` and a translucent `DrawPoint` over an opaque pixel, `DrawArray` copying raw, the alpha kept over a transparent layer and combined over a translucent one, `DrawCanvas` and `DrawImage` with and without opacity, the stretched `DrawCanvas` at 200% and 150%, clipped at the top-left and with an opacity that blends every repeated row over its own background, and the region and scaled `DrawImage` overloads); `Bitmap_Basic` also loads a 32-bit BMP without alpha as opaque. The console colour tests (5), every cell: `ConsoleColor_CustomRoundTrip` (`Console.SetForegroundColor` and `SetBackgroundColor` take a colour outside the sixteen console colours, `GetForegroundColor` and `GetBackgroundColor` return it by value, a named colour included, and `Console.ResetColor` puts white on black back), `ConsoleColor_CustomPainted` (`Console.Clear` fills the canvas with the custom background, and a character written after it is drawn in the custom text colour over that background, with no other colour in its box), `ConsoleColor_CustomReadsNearest` (`Console.ForegroundColor` and `BackgroundColor` read the nearest console colour, `DarkRed` and `Black` here, a colour of the palette reads as itself, and saving `Console.ForegroundColor` then putting it back gives opaque `DarkRed`), `ConsoleColor_UndefinedRejected` (`Console.ForegroundColor` rejects 16 and -1 and `Console.BackgroundColor` rejects 16 with `ArgumentException`, as .NET does, and both keep the colour they had) and `ConsoleColor_SessionHook` (a session derived from `ConsoleSession` whose thread sets a custom text colour gets one `OnColorsChanged` call, during which `ExplicitForeground` is `DarkRed`, `ExplicitForegroundColor` is the colour set and the session's screen already holds it, while the primary console keeps its white text; the wait for the thread is bounded at 5 s on the `Stopwatch`). The display tests (4), every cell: `Display_PrimaryPresent` (a primary exists, the console's canvas has its width and a `Name` starting with its `DriverName`), `Display_PrimaryMatchesCell` (bare: the primary is the firmware display and it is the only one; virtio-gpu: `VirtioGpuDriver`'s display is primary beside the firmware one; vmware-svga: `VmwareSvgaDriver`'s display is the only one and `DriverDiagnostics` lists no display without a node path, the firmware display having been retired), `Display_ListedInDriverDiagnostics` (every display of the manager is a consumed `Display` device in `DriverDiagnostics`, with a null `NodePath` exactly for the firmware one) and `Display_ModeRequest_FollowsFacet` (`Canvas.GetFullScreen(new Mode(640, 480, ColorDepth.ColorDepth32))` reports 640x480 when the primary offers `IDisplayModes` and the real size otherwise; it runs after the facet tests, with only `Canvas3D_Discovery` after it, since it switches the mode they measure). `VirtioGpu_DriverState` (1), on the virtio-gpu cells: the primary yields a `VirtioGpuState` that is not faulted, has an interrupt or polls, counts at least one scanout, matches the primary's size and sent the probe's four commands; one `Display()` of the console's canvas grows `FlushCount` by one and `CommandsSent` by two. The SVGA tests (9), on vmware-svga: `Svga_AdapterFacet` (`ISvgaAdapter` with capabilities, `FifoMin` below `FifoMax`, no 3D negotiated on QEMU, no `ICanvas3DFactory`, the scanout enabled since the console programmed a mode), `Svga_DisplayModesFacet` (`IDisplayModes` listing 1024x768x32, the default the console chose), `Svga_HardwareCursorFacet` (`IHardwareCursor`; `TryDefine` returns false on QEMU, which has no alpha cursor; `Set(1, 1, false)` does not throw), then the FIFO wire tests, each of which captures `NextCommand`, reads the commands its calls wrote back dword by dword, and rewinds: `Canvas3D_SceneSetup_Fifo` opens the block by re-programming the display's own mode (so the FIFO is back at its start), turning the scanout off through the facet (so the host consumes nothing) and creating the SVGA3D canvas through `CreateCanvas3D`, which the later tests share, and pins the scene setup (context, colour and depth targets sized to the canvas, the two render target binds, viewport, depth range, seven render states, the untextured stage); `Canvas3D_MeshUpload_Fifo` (per stream a `SURFACE_DEFINE` of a buffer and a `SURFACE_DMA` from the framebuffer region, surfaces 3, 4 and 5 for the cube), `Canvas3D_MeshValidation`, `Canvas3D_DrawCube_Fifo`, `Canvas3D_CameraCaching_Fifo` and `Canvas3D_DisposedTexture_Rejected` (`CreateTexture` defines and uploads an A8R8G8B8 surface, `Dispose` destroys it, and a mesh mapping it is rejected without a write) follow, and the last one restores the scanout. `Camera3D_Defaults` and `Canvas3D_Discovery` (2), every cell: `Canvas.GetFullScreen()` is not a `Canvas3D` on any CI cell. Per cell on x64: bare 20 passed and 10 skipped, vmware-svga 29 passed and 1 skipped, virtio-gpu 21 passed and 9 skipped; arm64 runs bare and virtio-gpu. The UART log holds every cell's boot in order, with the `[Display] primary` line of each.

#### Audio Tests

`tests/Kernels/Cosmos.Kernel.Tests.Audio` runs on two profiles on both architectures, `bare` and `hda`, which adds QEMU's `intel-hda` with the `hda-duplex` codec the launcher attaches beside it and leaves the default NIC off, which the suite has no use for, and registers the same 22 tests on every cell. The engine plays the controller into QEMU's `none` backend (`-audiodev none`): a CI runner has no audio server, and QEMU's default backend then fails to open the codec's output voice, while `none` still takes the frames at the stream's rate, so the guest's stream engine advances in real time. The cell is read in `BeforeRun` from the device tree, a `pci` node whose `Description` ends with `class 04.03.00`, never from the profile name, so a driver that failed to bind fails the suite instead of skipping it; the device tests skip on bare with `no HD Audio controller on this cell, needs the hda profile`. The suite holds an `InternalsVisibleTo` grant from `Cosmos.Kernel.System` to count the completions the primary output reported (`AudioManager.Completions`) and to read the formats its contract lists, one from `Cosmos.Kernel.Drivers` to read whether the driver's `HdAudioState` connected the function's line, and suppresses `COSMOS0003` for `AudioFormat` and `AudioBitDepth` and `CA1416` for `Console.Beep(int, int)`, which .NET implements on Windows alone.

The manager tests (3): `Feature_Enabled` (`KernelFeatures.Audio` and `AudioManager.IsEnabled`), `Manager_CountMatchesCell` (one output at index 0, the primary, on hda; none, and every index empty, on bare) and, on bare alone, `Manager_PlayWithoutOutputRefused` (`AudioManager.Play` and `TryStartPlayback` both refuse and hand back no playback). The driver tests (2), on hda: `Driver_BoundByHdAudioDriver` (the controller's node is `Bound` by `HdAudioDriver`, which published one device and recorded no fault) and `Driver_OutputListedInDiagnostics` (`DriverDiagnostics` lists an `hda` device on the controller's node, published by `HdAudioDriver`, consumed and not withdrawn). The output tests (7), on hda: `Output_IdentityMatchesNode`, `Output_DefaultFormat` (signed 16-bit stereo at 48 kHz, idle, unclaimed, and the one layout the contract lists), `Output_TrySetFormat_AcceptsDerivableRates` (44.1, 96, 22.05, 8 and 192 kHz, then back to 48), `Output_TrySetFormat_RefusesOtherLayouts` (mono, unsigned 16-bit, 8, 24 and 32-bit, a rate the link cannot derive and a zero rate, with the format unchanged), `Output_WritableWhileStopped`, `Output_EngineDrainsRing` (a started output refuses a format change, takes whole frames until a write comes back short, and frees room as its engine reads the ring) and `Output_CompletionsFollowLine` (with the line connected, a running stream raises the buffer-completed interrupt and the driver reports it through its sink; without one, the stream runs and nothing is reported; the UART log says which: `line connected` on x64, `no line` on arm64, where the kit routes no PCI legacy line). The player tests (5), on hda: `Player_PlaysStreamToEnd` and `Player_RefusesUnsupportedFormat` on the calling thread, `Playback_CompletesOnThread` (`AudioManager.TryStartPlayback` claims the output at once, so a second playback is refused, and the playback ends `Completed` with the stream read to its end and its owned object disposed), `Playback_StopEndsEarly` (a three-second stream stopped once the output runs ends `Stopped` with the stream not read to its end) and `Wave_FromMemoryPlays` (a WAV file built in memory, with an odd-length `LIST` chunk before `data`, reads as the layout and length it declares and plays). The `Console.Beep` tests (5): `Beep_RejectsOutOfRange` on both cells (36 Hz, 32768 Hz, a zero and a negative length throw `ArgumentOutOfRangeException`, as on Windows), then on hda `Beep_PlaysForItsDuration` (`Console.Beep(440, 300)` holds the caller at least half its length, measured on the `Stopwatch`, returns within the 2 s bound and leaves the output released and stopped), `Beep_DefaultPlaysWindowsTone` (`Console.Beep()` plays its 200 ms the same way instead of writing a bell to a terminal) and `Beep_WhileOutputBusyReturnsAtOnce` (with a background playback holding the output, a one-second beep returns within 500 ms and the playback carries on), and on bare alone `Beep_WithoutOutputReturnsAtOnce` (both overloads return within 500 ms, without throwing). Every wait polls with `TimerManager.Wait`, which lets the scheduler run the playback thread in between, against a 2 s bound on the `Stopwatch`, never a count of sleeps, so a test's waits together stay inside the engine's 10 s stall window. Per architecture, bare reports 5 passed and 17 skipped and hda 20 passed and 2 skipped, 25 passed and 19 skipped of 44.

#### Storage Tests

`tests/Kernels/Cosmos.Kernel.Tests.Storage` runs on seven profiles, `ahci`, `nvme`, `usb`, `usb-ehci`, `usb-ohci`, `virtio-blk-pci` and `virtio-blk-mmio` (arm64 only), each attaching one disk (the three usb profiles the same stick on a qemu-xhci, a usb-ehci and a pci-ohci, attached at SuperSpeed, high speed and full speed), combined with the `acpi-off` modifier on x64 (12 cells) and with `gicv2`, `gicv3` and `acpi-off` on arm64 (42 cells), and registers the same 84 tests on every cell: 4 manager, 1 boot scan, 2 profile, 1 driver diagnostics, 12 device, 7 partition, 42 partition lifecycle (MBR mutation, the EBR chain, `PartitionManager`, the superfloppy), 2 bounds probes, 2 MMIO/PCI, 5 USB hot-plug, 5 PCI hot-plug and 1 reboot. `BeforeRun` takes the first writable entry of `StorageManager.Devices` as the cell's disk: on x64 the ISO the cell booted from is attached as an `ide-cd` on q35's AHCI controller, and the kit's `AhciDriver` publishes it beside the disk as `cdrom0`, the read-only medium `Manager_BootCdRegistered` checks (its name, its 2048-byte sectors, its `IRemovableMedia` facet, the one whole-medium partition the manager carries for it, the `IOException` a write throws) and that every count the suite asserts against the engine's one disk leaves out (`Manager_DuplicateRegistrationIgnored` compares the raw totals before and after a second registration, which the drive enters on both sides); the test skips on arm64, where the engine attaches the ISO as a virtio-scsi drive no driver binds. Every test that needs a disk skips where none bound, with `no block device bound for this profile` (`no block device bound for partition-table tests` in the two partition groups), which is a failure of `Manager_ExactlyOneDevice` on every cell: on x64 PCI enumerates with or without ACPI, and on arm64 the acpi-off cells take the ECAM host from the device tree the firmware exposes only then. The ahci and nvme cells' disks are published by the kit's `AhciDriver` and `NvmeDriver`, the usb, usb-ehci and usb-ohci cells' by the kit's `UsbMassStorageDriver`, the virtio-blk cells' by the kit's `VirtioBlkDriver`, and the storage manager's consumer registers each one during the driver stage. `Profile_DeviceKindMatches` checks the disk's name against the profile (`sata0`, `nvme0n1`, `usb0`, `vblk0`); `Manager_DeviceListedInDriverDiagnostics` finds it in `DriverDiagnostics` as a consumed, not withdrawn block device with the `DriverName` the cell expects on every profile; `Profile_NvmeInterruptModeMatches` reads `HasInterrupt` off the `NvmeNamespace`'s `Controller` and pins it where the cell determines it (interrupt on both x64 nvme cells, since the Local APIC comes up from `IA32_APIC_BASE` and routes MSI-X even when acpi-off leaves no MADT, and on arm64 gicv3; polling on gicv2 and on the arm64 acpi-off cells, where the ITS is not discovered), skipping elsewhere (`not an NVMe profile`, `interrupt mode not pinned by this cell`). The device and partition groups drive the disk through `IBlockDevice` and the ring's partition tables; `Boot_PartitionScanMatchesBootState` proves the scan the manager ran at boot, before `BeforeRun` (inside the publish on every cell); the two MMIO/PCI probes relocate the NVMe controller's BAR above 4 GiB on x64 while no command is in flight, through the `PciAccess` of the controller's `pci` node (found in `DriverEngine.Nodes` through the HAL grant by class 01 subclass 08): `Mmio_HighBar_RemappedOnDemand` reads the VS register back through the relocated BAR after `EnsureMmioMapped`, and `Pci_DescribeBar64_ReadsLiveConfig` checks the published node's BAR0 against the raw registers, then describes the function again through the PCI host and reads the relocated address whole from the new description; the hot-plug tests pull the stick out and back in through the engine's host requests, checking that the disk leaves the manager and its `usb:` node the tree, that a file open on it fails with `IOException`, and that the stick comes back as `usb0` with its data, on the next free root port on the xHCI and on the port it left on the EHCI and OHCI, where the engine pins it, and, on the virtio-blk-pci cells, the `PciHotPlug_*` tests pull the disk out of its root port and plug it back in through `pci-unplug` and `pci-plug`, checking that the disk leaves the manager and its function and virtio nodes the tree, that a read on the removed disk fails with `IOException`, and that it comes back as `vblk0` at the same node path with its data. The first test of each hot-plug group asserts that the thread following the change runs, the hot-plug thread of the host controller's state (`XhciState`, `EhciState` or `OhciState`, whichever the cell carries) or the `PcieRootPortState`'s slot thread, read through the HAL grant, and every wait after one host request shares one 8 s deadline on the `Stopwatch`: the request is the last protocol message before them, so a change that never shows up fails its assertions inside the engine's 10 s stall window instead of costing the cell; and `Boot_RebootAfterGptWrite`, last, stamps a GPT and reboots, so each cell with a disk boots twice and the second boot's scan finds the partition. On x64 the twelve cells report 898 passed, 110 skipped and 0 failed out of 1008; on arm64 the forty-two run the same 84 tests each, 3528 in all, with the same per-cell outcomes but for `Manager_BootCdRegistered`, skipped there. The Fat and File suites drive an in-memory block device and never name the manager, so the move of the storage drivers into the kit left them unchanged.

#### Random Tests

`tests/Kernels/Cosmos.Kernel.Tests.Random` checks the kernel CSPRNG in `Cosmos.Kernel.Core/Security` (see [Random numbers](../user/random.md)) through the grant Core gives the suite. The known-answer tests (6): `ChaCha20_Block_Rfc8439` (RFC 8439 section 2.3.2), `ChaCha20_Keystream_Rfc8439` (section 2.4.2, the 114-byte "sunscreen" plaintext, so a partial last block), `Blake2s_Abc_Rfc7693` (Appendix B), `Blake2s_Empty` (`69217a30...1ed0eef9`), `Blake2s_SelfTest_Rfc7693` (the Appendix E grand hash over keyed and unkeyed hashes of 0 to 1024 bytes at digest sizes 16 to 32) and `FastKeyErasure_NextKeyNeverOutput` (one request through `FastKeyErasure`: the next key is the first 32 bytes of the retired key's keystream, the output is the rest of it and never contains the next key, and the scratch is wiped). The entropy tests (2): `Hardware_Detection` (the CPUID or `ID_AA64ISAR0_EL1` probe runs, and an advertised instruction yields words that are neither zero, all ones nor repeated) and `KernelRandom_Seeding` (seeding completes, and draws from the instruction when one is advertised); both log what the cell has, and the jitter health verdict is logged, not asserted. The BCL tests (8): `Fill_TwoDrawsDiffer`, `Fill_ZeroLength` (the BCL's empty requests, and `KernelRandom.Fill` called directly with a count of 0, a negative count and a null buffer, which the BCL never passes down), `Fill_64KiB_Statistics` (bit balance within 1% of half, every byte value between 144 and 368 times, no 8-byte word twice), `Create_GetBytes_NonZero`, `GetInt32_Range`, `Guid_NewGuid_Differ` (version 4), `Fill_AcrossReseed` (past the request and the byte reseed intervals, each of which must grow `KernelRandom.ReseedCount`) and `Fill_ConcurrentThreads` (two threads released together from a start gate draw for 300 ms, many scheduler quanta, while the main thread waits on the timer: a shared sequence number taken before each draw must show their draws interleaved, the generator must reseed meanwhile, and no two of their draws may share their first 8 bytes). x64 cells run under KVM's `host` CPU or TCG's `max`, which have RDSEED and RDRAND; arm64's `cortex-a72` has no FEAT_RNG, so that cell exercises the jitter-only path, and its log carries the jitter-alone warning.

#### Iso9660 Tests

`tests/Kernels/Cosmos.Kernel.Tests.Iso9660` checks the ISO 9660 driver in `Cosmos.Kernel.System/FileSystem/Iso9660` on both architectures, with no profile. Its images are not committed: the project file runs xorriso, the tool every Cosmos ISO is built with (resolved by the `GetXorriso` target of `Cosmos.Build.Common`), over the trees under `Fixtures/` at compile time, with ownership, modes and every time stamp pinned (2026-10-28 12:00:00 UTC) so that the bytes do not depend on the checkout, the clock or the time zone, and embeds the two images in the kernel, which reads them through Core's `ResourceManager` (the grant is in `Cosmos.Kernel.Core.csproj`). `Fixtures/rockridge/` is mapped with Rock Ridge: a 140-character name whose `NM` entry spills into a `CE` continuation, a directory past depth 8 that xorriso relocates into `rr_moved` (`CL`, `RE`, `PL`), forty entries that spread a directory over four logical blocks, a 10 000-byte file ending in a partial block, a 200 KiB pattern the build generates, an empty file, symbolic links to a file, to a directory and to nothing, and an empty directory. `Fixtures/level1/` is mapped with level 1 identifiers alone and a Joliet descriptor the driver must skip. The Rock Ridge image is mounted twice, from a 2048-byte-sector device (a CD) and from a 512-byte-sector one (a USB stick the image was written to).

The cells: mounting (`Test_Mount_*`, `Test_StatFs`, `Test_FormatAndDestroy_Refused`), listing (`Test_RootListing_*`, `Test_Listing_*`), lookup (`Test_Lookup_*`: exact names on Rock Ridge, case-insensitive on level 1, the long name, the relocated directory, `.` and `..`), reading (`Test_Read_*`: whole, in 4 097-byte chunks so the head, body and tail of a read all run, seeked, line by line, with the device-read count of a 200 KiB file bounded), attributes (`Test_Attributes_*`: read-only, the pinned stamps, distinct inode numbers for the entries that share an extent), symbolic links (`Test_Symlink_*`), the refusals (`Test_ReadOnly_*`: each mutation is a plain `IOException` through `System.IO` and `false` through `VfsManager`), `Test_Unmount_And_Remount` and `Test_TwoMounts_SameDevice`, and the boot CD (`Test_BootCd_*`), on x64 only: the ISO the cell booted from, which the engine attaches as an `ide-cd` on q35's AHCI controller and the kit's `AhciDriver` publishes as `cdrom0`, is found in `StorageManager.Devices` by its read-only facet, read at sector 16 for the primary volume descriptor, carried by the manager as one whole-medium partition, mounted from the drive to read back `limine.conf` and the ELF magic of this kernel's image, a write refused with `IOException`, then read through that mount for the files the suite's project ships on its own ISO (`isoFiles/shipped/`, at the ISO root with its folder, a name with spaces and a `.cs` file the build must leave out of the compilation, and two fixture files as `CosmosIsoFile` items, one renamed by its `IsoPath`, one placed by an `IsoPath` ending in `/`), then mounted from that partition to read the same `limine.conf`; on arm64 the engine attaches the ISO as a virtio-scsi drive no driver binds, and the four cells skip with `the boot medium is not a block device on this cell`.

### Running Kernel Tests

#### From VS Code

**Using Tasks (recommended):**
1. Press `Ctrl+Shift+P` → "Tasks: Run Task"
2. Select one of:
   - **Run Test: HelloWorld (x64)**: Console + XML output
   - **Run Test: HelloWorld (x64, Console Only)**: Console output only
   - **Run Test: HelloWorld (ARM64)**: ARM64 test with XML output
   - **Dev Test: HelloWorld (x64)**: Developer mode with verbose output

**Debug test runner:**
1. Open the Run & Debug panel (`Ctrl+Shift+D`)
2. Select a configuration:
   - **Debug Test Runner (HelloWorld x64)**
   - **Debug Test Runner (HelloWorld ARM64)**
3. Press `F5`

#### From the Command Line

```bash
# Run test with XML output
dotnet run --project tests/Cosmos.TestRunner.Engine/Cosmos.TestRunner.Engine.csproj -- \
  tests/Kernels/Cosmos.Kernel.Tests.HelloWorld \
  x64 \
  60 \
  test-results.xml

# Run test with console output only
dotnet run --project tests/Cosmos.TestRunner.Engine/Cosmos.TestRunner.Engine.csproj -- \
  tests/Kernels/Cosmos.Kernel.Tests.HelloWorld \
  x64 \
  60
```

**Arguments:**
1. Kernel project path (absolute or relative)
2. Architecture: `x64` or `arm64`
3. Timeout in seconds
4. *(Optional)* XML output path (JUnit format)
5. *(Optional)* Mode: `ci` or `dev`

**Options:** `--coverage` instruments the kernel for code coverage. `--framework=net10.0` builds it for .NET 10: the test kernels target `net11.0`, which `tests/Kernels/Directory.Build.props` sets, and the option passes the other target framework as `CosmosTestFramework`, since restore ignores a `TargetFramework` given on the command line. `make test KERNEL=Runtime FRAMEWORK=net10.0` does the same.

**Recommended timeouts:**

| Suite | x64 | ARM64 |
|-------|-----|-------|
| HelloWorld | 60 s | 90 s |
| Memory | 180 s | 300 s |
| Drivers | 60 s | 120 s |
| Pci | 60 s | 90 s |
| Graphic | 60 s | 90 s |
| Storage | 90 s | 180 s |

### Output Formats

#### Console (colored)

```
================================================================================
Starting test suite: HelloWorld Basic Tests
Architecture: x64
Time: 2025-11-05 04:06:48
================================================================================
[1] Test_BasicArithmetic: PASSED (15ms)
[2] Test_BooleanLogic: PASSED (12ms)
[3] Test_IntegerComparison: PASSED (10ms)
================================================================================
Suite: HelloWorld Basic Tests
Total tests: 3 | Passed: 3 | Failed: 0 | Skipped: 0 | Duration: 0.04s
================================================================================
ALL TESTS PASSED
================================================================================
```

#### XML (JUnit format)

```xml
<?xml version="1.0" encoding="utf-16"?>
<testsuites name="HelloWorld Basic Tests" tests="3" failures="0" skipped="0" time="0.037">
  <testsuite name="HelloWorld Basic Tests" tests="3" failures="0" skipped="0" time="0.037">
    <properties>
      <property name="architecture" value="x64" />
    </properties>
    <testcase name="Test_BasicArithmetic" classname="HelloWorld Basic Tests" time="0.015" />
    <testcase name="Test_BooleanLogic" classname="HelloWorld Basic Tests" time="0.012" />
    <testcase name="Test_IntegerComparison" classname="HelloWorld Basic Tests" time="0.010" />
  </testsuite>
</testsuites>
```

### Exit Codes

| Code | Meaning |
|------|---------|
| 0 | All tests passed (skipped tests are acceptable) |
| 1 | Tests failed or execution error |
| 137 | Timeout (SIGKILL) |

---

## UART Debug Protocol

Test kernels communicate results back to the host engine over a binary protocol embedded in the QEMU serial (UART) stream. The protocol is defined in `tests/Cosmos.TestRunner.Protocol/` and is ported from the CosmosOS debug connector.

### Framing

Every message is prefixed with a 4-byte magic signature, followed by the command byte and a 2-byte little-endian payload length:

```
[Magic: 4 bytes][Command: 1 byte][Length: 2 bytes LE][Payload: N bytes]
```

- **Magic**: `0x07 0x08 0x74 0x19` (i.e. `0x19740807` in little-endian, `SerialSignature` in `Consts.cs`)
- **Command**: one of the `Ds2Vs` constants (see table below)
- **Length**: number of payload bytes that follow

After the final `TestSuiteEnd` message the kernel also sends an 8-byte termination marker (`0xDE 0xAD 0xBE 0xEF 0xCA 0xFE 0xBA 0xBE`) so the engine can kill QEMU immediately without waiting for the full timeout.

### Commands (Kernel → Host, `Ds2Vs`)

Test-runner-specific commands occupy the range **100-109**. The original CosmosOS debug commands (0-25) are also defined but are not used by the test runner.

| Command | Value | Payload format | Description |
|---------|-------|----------------|-------------|
| `TestSuiteStart` | 100 | `[ExpectedTests: 2 LE][SuiteName: UTF-8]` | Sent once when the test suite begins |
| `TestStart` | 101 | `[TestNumber: 2 LE][TestName: UTF-8]` | Sent before each test executes |
| `TestPass` | 102 | `[TestNumber: 2 LE][DurationMs: 4 LE]` | Sent when a test passes |
| `TestFail` | 103 | `[TestNumber: 2 LE][ErrorMessage: UTF-8]` | Sent when an assertion fails |
| `TestSkip` | 104 | `[TestNumber: 2 LE][SkipReason: UTF-8]` | Sent when a test is explicitly skipped |
| `TestSuiteEnd` | 105 | `[Total: 2 LE][Passed: 2 LE][Failed: 2 LE][Skipped: 2 LE]` | Sent once when the test suite ends |
| `ArchitectureInfo` | 106 | `[ArchId: 1][CpuCount: 1]` | Sent on kernel startup (arch IDs: 1=x86, 2=x64, 3=ARM32, 4=ARM64) |
| `CoverageData` | 107 | `[HitCount: 2 LE][MethodId: 2 LE]...` | Sent after the suite ends by a kernel built with coverage |
| `TestDestructiveReached` | 108 | `[TestNumber: 2 LE]` | Sent by `TR.RunDestructive` right before an action that never returns (reboot, shutdown) |
| `HostRequest` | 109 | `[Request: ASCII]` | Asks the engine to change the machine under the running guest (see below) |

### Message Flow

A typical session looks like this:

```
→ TestSuiteStart  (suiteName="HelloWorld Basic Tests", expectedTests=3)
→ TestStart       (testNumber=1, testName="Test_BasicArithmetic")
→ TestPass        (testNumber=1, durationMs=15)
→ TestStart       (testNumber=2, testName="Test_BooleanLogic")
→ TestPass        (testNumber=2, durationMs=12)
→ TestStart       (testNumber=3, testName="Test_IntegerComparison")
→ TestPass        (testNumber=3, durationMs=10)
→ TestSuiteEnd    (total=3, passed=3, failed=0, skipped=0)
→ [0xDE 0xAD 0xBE 0xEF 0xCA 0xFE 0xBA 0xBE]  ← termination marker
```

### Parser

`tests/Cosmos.TestRunner.Engine/Protocol/UartMessageParser.cs` reads the raw UART log captured by QEMU (`uart-output.log`), scans byte-by-byte for the magic signature, validates the command byte and length, then dispatches to the appropriate parse helper.

Corruption detection: the `TestSuiteEnd` payload is validated by checking `total == passed + failed + skipped`. If this invariant does not hold (e.g. due to a timer-interrupt interleave corrupting UART bytes), the end message is ignored and results fall back to the individually tracked counters.

The engine reads payloads of up to 1,024 bytes, `CoverageData` excepted, and drops a longer frame as noise. `TestRunner` therefore cuts a longer failure message or skip reason, which then ends in `... (cut)`.

A failure whose frame is lost still fails the run. When `TestSuiteEnd` counts more failed tests than the log holds, the engine fails every test that has no result, or adds a `Lost failure` entry when they all have one.

### Host Requests

A test calls `TR.RequestHost(request)` when it needs the machine changed under it, or the host to act, and the engine carries the request out as soon as the frame shows up on the UART, through QEMU's QMP monitor for the machine requests and through its own TCP test server for `tcp-connect` and `tcp-halfclose`:

| Request | Effect |
|---------|--------|
| `usb-unplug [n]` | Pulls USB stick `n` (0 by default) off the USB host controller the profile names |
| `usb-plug [n]` | Plugs it back in, on the same disk image and the same bus, and on the root port it left where the controller pins ports (the EHCI and OHCI models) |
| `pci-unplug [n]` | Deletes hot-pluggable PCI disk `n` (0 by default) from QEMU, which raises the slot's attention button and finishes the removal when the guest powers the slot off |
| `pci-plug [n]` | Adds it back behind the same root port, on the same disk image; the guest powers the slot on and places the function's registers |
| `usb-kbd-unplug` | Pulls the profile's USB keyboard off the USB host controller the profile names |
| `usb-kbd-plug` | Plugs it back in, on the same bus, on the port it left where the controller pins ports (behind the hub when the profile asked for one) and with the same `usb_version` |
| `key-press <qcode>` | Presses and releases one key by its QEMU QKeyCode name (`a`, `ret`, `spc`, ...); QEMU releases it after its default hold time of 100 ms |
| `mouse-move <dx> <dy>` | Moves the pointer by `dx`, `dy` in device units, as one `input-send-event` with two relative events |
| `mouse-button <left or middle or right> <down or up>` | Presses or releases a pointer button |
| `tcp-connect` | Connects the engine's TCP test server to the kernel's TCP server on port 5558 and runs the `TEST_FROM_HOST` echo exchange; the Network suite's `TCP_ServerAccept` sends it right after `listener.Start()`, so the SYN leaves while the listener is up (port 5558 is a `hostfwd`, which slirp accepts on the host side at once, whether or not the guest listens, while the kernel refuses a SYN to a port nobody listens on: a connect made on a clock misses a listener that comes up late, #3361) |
| `tcp-halfclose` | Connects the engine's TCP test server to the kernel's TCP server on port 5558, sends `HALF_CLOSE_REQUEST`, shuts down its sending side and reads the answer until the kernel closes; the Network suite's `TCP_ServerHalfClose` sends it right after `listener.Start()`, for the same reason as `tcp-connect` |

Nothing replies. The test waits for the change itself, and must see it within 10 s: that long without a protocol message and the engine takes the kernel for hung. The keyboard requests take no index: a profile has one `usb-kbd` keyboard at most; the PCI requests index the profile's hot-pluggable disks (`"hotplug": true` on a `virtio-blk` disk). Every cell launches QEMU with a monitor; a request the run cannot carry out is reported and dropped (`[Monitor] usb-kbd-unplug failed: the profile attaches no USB keyboard`), and the guest's test fails by timing out. The Storage suite's `UsbHotPlug_*` and `PciHotPlug_*` tests and the Drivers suite's `Usb_Keyboard_*`, `Usb_Mouse_*`, `Ps2_*` and `Pci_HotPlug_*` tests are the examples.

### Host → Kernel Commands (`Vs2Ds`)

The test runner currently does not send commands to the kernel. The `Vs2Ds` class (`Noop=0`, `Continue=4`, `Ping=17`) is inherited from the CosmosOS debug connector and reserved for future use.

---

## Project Structure

```
tests/
├── Cosmos.TestRunner.Engine/        # Host-side test runner
│   ├── Engine.cs                    # Main orchestration
│   ├── Engine.Build.cs              # NativeAOT build pipeline
│   ├── Program.cs                   # CLI entry point
│   ├── TestConfiguration.cs         # Configuration
│   ├── TestResults.cs               # Result model
│   ├── Hosts/                       # QEMU host implementations
│   │   ├── IQemuHost.cs
│   │   ├── QemuMonitor.cs           # The QMP monitor: USB and PCI hot-plug, key and pointer injection
│   │   ├── QemuX64Host.cs
│   │   └── QemuARM64Host.cs
│   ├── OutputHandlers/              # Result output formats
│   │   ├── OutputHandlerBase.cs
│   │   ├── OutputHandlerConsole.cs  # Colored terminal output
│   │   ├── OutputHandlerXml.cs      # JUnit XML output
│   │   └── MultiplexingOutputHandler.cs
│   └── Protocol/
│       └── UartMessageParser.cs     # Binary message parser
├── Cosmos.TestRunner.Framework/     # In-kernel test framework
│   ├── TestRunner.cs                # Start / Run / Skip / Finish
│   └── Assert.cs                    # Assertion helpers
├── Cosmos.TestRunner.Protocol/      # Shared protocol definitions
│   ├── Consts.cs                    # Magic signature and constants
│   └── Messages.cs                  # Typed message classes
├── Cosmos.Kernel.Tests.System/      # Unit tests: Cosmos.Kernel.System (NUnit)
├── Cosmos.Tests.Build.Asm/          # Unit tests: Clang assembly build task
├── Cosmos.Tests.Build.Analyzer.Patcher/ # Unit tests: plug analyzer
├── Cosmos.Tests.Scanner/            # Unit tests: plug scanner
├── Cosmos.Tests.Patcher/            # Unit tests: IL patcher
├── Cosmos.Tests.SourceGenerators/   # Unit tests: entry point and driver manifest generator
├── Cosmos.Tests.NativeWrapper/      # Runtime assets (no tests)
├── Cosmos.Tests.NativeLibrary/      # Native code for tests (no tests)
└── Kernels/                         # Kernel test projects
    ├── Cosmos.Kernel.Tests.HelloWorld/
    │   ├── Kernel.cs
    │   └── Bootloader/limine.conf
    └── Cosmos.Kernel.Tests.Memory/
        ├── Kernel.cs
        └── Bootloader/limine.conf
```

`tests/Cosmos.Kernel.Tests.System/` holds the host-side tests of `Cosmos.Kernel.System`. It takes a project reference on the library and an `InternalsVisibleTo` grant from it, and its folders mirror the library's (`Network/`, `Network/Protocols/`, `Input/`, `FileSystem/Ext2/`). Logic of the lower layers that needs no hardware is tested there too, such as the routing and sharing of PCI lines of `Cosmos.Kernel.HAL`, under `DriverKit/`.

---

## Writing a Test Kernel

### Minimal Example

Test kernels inherit from `Cosmos.Kernel.System.Kernel` and run all tests inside `BeforeRun()`. Use the `TR` alias for `TestRunner` and `Assert` for assertions.

```csharp
using Cosmos.Kernel.Core.IO;
using Cosmos.TestRunner.Framework;
using Sys = Cosmos.Kernel.System;
using TR = Cosmos.TestRunner.Framework.TestRunner;

namespace Cosmos.Kernel.Tests.MyTests;

public class Kernel : Sys.Kernel
{
    protected override void BeforeRun()
    {
        // Initialize test suite (expectedTests must equal the total number of TR.Run + TR.Skip calls)
        TR.Start("My Test Suite", expectedTests: 3);

        TR.Run("Test_Addition", () =>
        {
            int result = 2 + 2;
            Assert.Equal(4, result);
        });

        TR.Run("Test_StringOps", () =>
        {
            string str = "Hello";
            Assert.Equal("Hello", str);
            Assert.NotNull(str);
        });

        // Mark unsupported operations as skipped rather than letting them crash
        // TR.Skip also counts toward expectedTests
        TR.Skip("Test_Unsupported", "Feature not implemented");

        TR.Finish();

        Serial.WriteString("[Tests Complete - System Halting]\n");
        Stop();
    }

    protected override void Run()
    {
        // Tests completed in BeforeRun, nothing to do here
    }

    protected override void AfterRun()
    {
        Cosmos.Kernel.Kernel.Halt();
    }
}
```

### Kernel Lifecycle

The `Sys.Kernel` base class drives a fixed lifecycle:

1. `OnBoot()`: system initialization (called automatically, rarely overridden)
2. `BeforeRun()`: **run all tests here**, then call `Stop()`
3. `Run()`: called in a loop until `Stop()` is invoked; leave empty for test kernels
4. `AfterRun()`: called once after the loop exits; call `Cosmos.Kernel.Kernel.Halt()` here

### Available Assertions

```csharp
// Equality: typed overloads (int, uint, long, byte, bool, string, byte[], int[])
Assert.Equal(expected, actual);
Assert.Equal<T>(expected, actual);   // Generic overload (requires IEquatable<T>)

// Null checks
Assert.Null(obj);
Assert.NotNull(obj);

// Boolean
Assert.True(condition);
Assert.True(condition, "message");
Assert.False(condition);

// Manual failure
Assert.Fail("Custom error message");
```

> `Assert` uses static failure state (no exceptions) for NativeAOT compatibility.
> Only the first failure per test is recorded; subsequent assertions in the same `TR.Run` block are still evaluated.

### Test Status

| Status | When |
|--------|------|
| **Passed** | Test completed without assertion failures |
| **Failed** | Assertion set the failure state inside `TR.Run` |
| **Skipped** | Test explicitly marked via `TR.Skip(name, reason)` |

### Adding a New Test Suite

1. Create a kernel project under `tests/Kernels/Cosmos.Kernel.Tests.{Name}/`
2. Copy `.csproj` and `Bootloader/limine.conf` from an existing suite; update the ELF path in `limine.conf`
3. Implement tests using `TestRunner.Framework`
4. Add a CI job in `.github/workflows/kernel-tests.yml`:
   - Copy an existing `*-tests` job, rename it, and update the kernel path
   - Add a corresponding `{name}-results` job, which renders the PR comment
   - Add the new job to the `test-summary` dependencies
5. Add VS Code tasks in `.vscode/tasks.json`

---

## CI Integration

The CI workflow (`.github/workflows/kernel-tests.yml`) runs kernel integration tests for .NET 11 and .NET 10, on x64 and ARM64: each suite builds its kernel four times, for `net11.0` and `net10.0` on each architecture.

**Jobs:**
- `helloworld-tests`: Matrix build for net11.0/net10.0 and x64/arm64
- `helloworld-results`: Renders the combined PR comment into a `pr-comment-helloworld` artifact
- `memory-tests`: Matrix build for net11.0/net10.0 and x64/arm64
- `memory-results`: Renders the combined PR comment into a `pr-comment-memory` artifact
- one such pair per suite, through `fat-tests`/`fat-results`, `file-tests`/`file-results` and `iso9660-tests`/`iso9660-results`
- `test-summary`: Final status summary

**Triggers:**
- Push to `main`
- Pull requests (any branch)
- Manual dispatch with architecture selection

**PR Comments:** Each test suite gets one comment with a column per target framework and architecture, showing test counts and links to artifacts. The `*-results` jobs only render the comment: a `pull_request` run for a pull request from a fork holds a read-only token and cannot post. `.github/workflows/kernel-test-comment.yml` runs on `workflow_run` once Kernel Tests or Kernel Coverage completes, in the base repository and with write access whatever the origin of the pull request, downloads the `pr-comment-*` artifacts and posts or updates the comments. It trusts the PR number in an artifact only when that pull request's head is the run's head commit, and GitHub runs it from the default branch, so a change to it takes effect after merge.

**Artifacts (30-day retention):**
- `test-results-{suite}-{framework}-{arch}.xml`: JUnit XML results
- `uart-log-{suite}-{framework}-{arch}`: Full UART output
- `{Suite}-Test-ISO-{framework}-{arch}`: Bootable kernel ISO + ELF

`kernel-test-run.yml` takes the target frameworks as a JSON list (`frameworks`, both by default). Kernel Coverage passes `["net11.0"]`: its report merges the methods each suite hit, and Core does not have the same methods in its two builds.

### Example CI Step

```yaml
- name: Run Cosmos Tests
  run: |
    dotnet run --project tests/Cosmos.TestRunner.Engine/Cosmos.TestRunner.Engine.csproj -- \
      tests/Kernels/Cosmos.Kernel.Tests.HelloWorld \
      x64 \
      120 \
      test-results.xml \
      ci

- name: Publish Test Results
  uses: dorny/test-reporter@v1
  if: always()
  with:
    name: Cosmos Tests
    path: test-results.xml
    reporter: java-junit
```

---

## Performance Reference

| Stage | x64 | ARM64 |
|-------|-----|-------|
| Kernel build | ~60 s | ~70 s |
| HelloWorld execution | 2-5 s | 5-10 s |
| Memory execution | 60-120 s | 120-240 s |

---

## Troubleshooting

### Timeout
- Increase the timeout argument
- Check `uart-output.log` for boot issues
- Verify QEMU is installed: `qemu-system-x86_64 --version`

### Build Failures
- Run `.devcontainer/postCreateCommand.sh` to rebuild the framework
- Restore NuGet packages: `dotnet restore`
- Verify .NET 9 SDK is installed

### ARM64 Issues
- Ensure UEFI firmware is present: `~/.cosmos/tools/qemu/share/qemu/edk2-aarch64-code.fd`
- Use a longer timeout (90 s+ for HelloWorld, 180 s+ for Memory)

### #UD Exceptions (Invalid Opcode)
Some operations may trigger Invalid Opcode faults depending on the runtime state. Use `TR.Skip()` to mark them instead of letting the kernel crash.
