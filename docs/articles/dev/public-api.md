# Public API Tracking

The public surface of the kernel packages is declared in text files checked into the repository, enforced by Roslyn analyzers at build time, guarded against breaking changes at release time, and published as one frozen documentation site per release. This page states the policy that decides what is public, then the three mechanisms and the contributor workflow they impose.

---

## The policy

Three rules decide what is public:

1. **One supported ring.** `Cosmos.Kernel.System` is the API kernels program against: tracked, documented, frozen at release, with deprecation cycles applying there and only there. A contract type from another assembly rides along as public only when a kernel can obtain one or meaningfully supply one through the ring. `IBlockDevice` in `Cosmos.Kernel.HAL` is the one device contract that qualifies, and it qualifies on both halves: `StorageManager.PrimaryDevice`, `Devices` and `GetDevice` hand a kernel a device, DevKernel reads and writes blocks straight through it, 31 public members take one as a parameter, and the Fat and File suites each implement one of their own and drive it, holding no grant to `Cosmos.Kernel.HAL` (the Fat suite's grant is to the ring, which is a different question). `MacAddress` follows it because the packet seam and `NetworkManager.MacAddress` both hand one out. The VFS contracts are not among them: nothing below the ring implements or calls one, so they are declared in the ring itself, in `Cosmos.Kernel.System.FileSystem` beside `VfsManager` and the handles. Everything else in those other assemblies is internal, including contracts that a `Register` method happens to name: the tick source and the network devices are registered only by this assembly's own `LibraryInitializer` and its network consumer, the input devices are the driver kit's `IKeyboard` and `IPointer` kinds, and a kernel reads `KeyboardManager.ReadKey`, `MouseManager.X` and `NetworkManager.LinkUp`, never the device. Nor do the platform contracts (`IPortIO`, `ICpuOps`, `IPowerOps`, `IInterruptController`, `IRQContext`) or the boot contract `IPlatformInitializer`, since `PlatformHAL` is internal and no kernel can register or obtain one.

   Beware the weaker version of this test, "a ring signature names it". It passes anything somebody once wrote a `Register` overload for and fails an identical contract nobody did, which is how `IKeyboardDevice` and `IGraphicDevice` ended up on opposite sides of the same question. `IGraphicDevice` has since been deleted, when the display moved onto the driver kit: a display is a kit device kind now, `IDisplay` on the experimental seam, and a kernel reads `DisplayManager` and draws through `Canvas`. `IKeyboardDevice` followed when the PS/2 keyboard and mouse moved onto the kit: a keyboard is a kit device kind now, `IKeyboard` on the experimental seam.

   `INetworkDevice` shows how far that weaker test can carry a type. Thirteen ring members took one, which reads as decisive until you count what a kernel does with the handle: it reads `Name`, `MacAddress`, `LinkUp` and `Ready`, and null-checks it. Across DevKernel and the network suite nothing ever called `Enable`, `Disable`, `Initialize` or `Send` on it, nothing asked for `GetDevice(1)`, and `RegisterDevice` had exactly one caller, this assembly's own `LibraryInitializer`. `NetworkManager` was already fronting `LinkUp` and `Send` off the primary device, so the facade was half built and callers were reaching past it. Adding the four missing facts finished it and the contract went internal, which is what `KeyboardManager` and `MouseManager` had done all along.

   Hiding a contract must not hide a capability with it. `INetworkDevice` was the only way to name a device, so the ring grew `NetworkAdapter`, a handle carrying the registration index, with `NetworkManager.GetAdapter`, a settable `NetworkManager.Primary`, an adapter overload of `IPConfig.Enable`, and `NetworkAdapter.IPConfig` for the configuration in force on one. The ring owns the handle, a kernel genuinely obtains one, and the members a kernel never called stay behind it.

   The test then runs again member by member, because a type earning its place does not carry its whole class with it. `SoftwareTimer` is public: `TimerManager.Schedule` returns one and `Cancel` takes it back. The registry entry behind it is not: `TimerManager` constructs it, and its `SetActive`, `Tick` and `Invoke` belong to the tick source that owns the registry; a kernel calling them advances another timer's countdown, runs an interrupt-context callback from thread context, or deactivates an entry without unregistering it. What the handle leaves public, `TimeoutNs`, `Recurring` and `IsActive`, is what a caller can read off it without breaking the thing behind it. Handle and entry are two types for a layering reason rather than a policy one: `TickSource` holds the registry and ticks it from the interrupt path, and the HAL cannot reference the ring, so the entry, `TimerEntry`, stays internal in `Cosmos.Kernel.HAL.Timers` beside `TickSource`, and `SoftwareTimer` is the ring's own handle over one, in `Cosmos.Kernel.System.Timers` beside the manager that hands it out.

   A corollary of that same rule: the ring must not document a capability it does not offer. `TimerManager.Schedule` and `ScheduleRecurring` both told kernels to use `AlarmSystem` for callbacks that need thread context, and `AlarmSystem` is internal to `Cosmos.Kernel.Core`. So the ring handed out the interrupt-context half, where a callback must not block, allocate or take a lock, and pointed at the safe half through a wall. `AlarmManager` is the ring route to it, forwarding to the internal implementation; it is a separate manager rather than three more methods on `TimerManager` because calling the wrong one deadlocks, and the manager name is what makes the context visible at the call site. Two managers that a kernel picks between by execution context must not also differ in shape, so `Schedule` and `ScheduleRecurring` take `(Action callback, TimeSpan delay)` on both and `Cancel` returns `true` on both only when the callback was still pending. Converging the shape makes the one thing that cannot converge worth stating on the ring: an alarm's own scheduling calls park on a mutex, so they may be made from thread context only, while the timer's mask interrupts and may be made from anywhere. What stays different is what each one hands back: `AlarmSystem` owns its alarms and is internal to `Cosmos.Kernel.Core`, so the ring can only return a `ulong` id for one, while the other returns a `SoftwareTimer` over the entry the tick source's registry holds.

   The same rerun deleted `NetworkConfigManager`. It read as the manager for `IPConfig`, but it held only half of it: configuring one device wrote the same config to `IPConfig`'s routing list, to the manager's device-keyed list and to its current pointer, three stores written together and cleared apart, with the two `Remove` methods that would desynchronize them both dead. The device-keyed lookup moved onto `NetworkAdapter.IPConfig`, where the ring already keeps every other per-device fact, and the routing list became the only store. `DnsConfig` keeps its own list rather than gaining a manager to match, because a nameserver list is global to the resolver while an IPv4 config belongs to one device.
   A member that cannot answer anything but one value is not a member. `Address.IsIpv4` read `Parts.Length == 4` on a type whose every constructor produces exactly four bytes, so it was a constant `true`, `IsIpv6` a constant `false`, and `CompareTo`'s "not the same family" throw tested the constant against itself. `MacAddress.IsValid` went the same way for the same reason. Delete these rather than rename them: a rename keeps the ring slot and proves nothing, and the same rerun deleted `Address.IsLoopbackAddress`, `IsAPIPA` and `CIDRToAddress` because nothing called them, while `IsBroadcastAddress`, `ToUInt32` and `ToSpan` went internal because something did. The ring must also not offer a third spelling of a question it already answers twice: `NetworkManager.HasDevice` was `DeviceCount > 0` and `Primary.IsValid` under a third name.

   Acronym casing follows the .NET rule, which is worth stating because it points one way only: an acronym of two letters stays capitalised (`IPPacket`, `SourceIP`), one of three or more is Pascal-cased (`IcmpType`, `UdpDataLength`, `MacAddress`). So `NetworkManager.MacAddress` was already right, and `EthernetPacket.DestinationMAC` and the address type itself, then `MACAddress`, were not. One rename in that sweep does not compile: `TcpPacket.TCPFlags` cannot become `TcpFlags`, because the enum `TcpFlags` lives in the same namespace and the class body evaluates `(byte)TcpFlags.SYN`, which a `byte`-typed property of that name shadows (CS1061). It is `FlagBits`. Wire-format field names that mirror a header keep their spelling, which is why `TcpFlags.ACK` and `DnsPacket.AnswerRRs` stay as they are. Namespace and folder names follow the rule too: the protocol namespaces under `Cosmos.Kernel.System.Network.Protocols` are `Arp`, `Dns`, `Tcp`, `Udp` and `IPv4.Dhcp`, while `IPv4` and `IPv6` keep their two capitals.

2. **Chosen experimental seams.** Extension points are opened deliberately and marked `[Experimental]`: public and usable now, no compatibility promise, promoted to stable by removing the attribute once proven. Referencing one is a build error until the consuming project suppresses its diagnostic ID, which is the consumer's acknowledgement of that contract. The scheduler policy seam in Core is the first, the packet seam in System is the second; the driver kit in the HAL is the third.
3. **Everything else is internal.** Visibility is never the extension mechanism; seams are. First-party assemblies and the white-box test kernels reach internals through `InternalsVisibleTo`; anyone else goes through `[UnsafeAccessor]`/`[UnsafeAccessorType]` ([Accessing internals](accessing-internals.md)) and accepts that internals change without notice.

The enforcement test is mechanical: `examples/DevKernel` must compile with no `InternalsVisibleTo` grant. If DevKernel needs a symbol, the symbol becomes public or gets a `Cosmos.Kernel.System` facade; if it does not, the symbol stays internal.

One public type in the ring is not for kernels. `Cosmos.Kernel.System.Internal.KernelEntry` registers and starts the kernel for the entry point the build generates, and that generated code compiles into the kernel's own assembly, so it can only call a public member, the way the generated driver manifest calls the public `DriverRegistry.Register`. The type is tracked like the rest of the ring and marked `[EditorBrowsable(EditorBrowsableState.Never)]`, and in the ring the `Cosmos.Kernel.System.Internal` namespace holds that type alone: it is the namespace the generated `CosmosEntryPoint` and `DriverManifest` already declare in every kernel's assembly. Kernel code reaches the running kernel through `Kernel.Current`. Both replaced a root-level `Global` class that held the plumbing and the running kernel together, at the top of the ring beside `Kernel`.

| Assembly | Surface |
|----------|---------|
| `Cosmos.Kernel.System` | The supported ring |
| `Cosmos.Kernel.HAL` | The driver kit seam (`[Experimental]`), `IBlockDevice` and `MacAddress`, tracked; the boot contract, the firmware clock, the tick source base and its timer entries, ports internal |
| `Cosmos.Kernel.Drivers` | The twenty-five shipped driver classes, with their parameterless constructors and `Driver` overrides and nothing else: the manifest generated into each kernel constructs them, and a package cannot grant internals to a kernel it does not know. Everything else (the state objects, the transports, the SVGA adapter facet) is internal, read back by the test suites through `InternalsVisibleTo`; tracked, and left out of the API reference; a driver assembly held to the User layer |
| `Cosmos.Kernel.Core` | The scheduler seam (`[Experimental]`) and nothing else, tracked |
| Arch assemblies, Native, Plugs, Debug, Boot.Limine, `Cosmos.Kernel` | Internal, `InternalsVisibleTo` for first-party |

The last row is policy rather than tracked enforcement: those assemblies are untracked, and their remaining public types shrink as they are touched.

Experimental seams carry diagnostic IDs:

| ID | Seam |
|----|------|
| `COSMOS0001` | The scheduler policy seam: `IScheduler`, `SchedulerManager`, `SchedulerThread`, `PerCpuState`, `SchedulerExtensible`, `CpuLockScope`, `SchedulerThreadState`, `SchedulerThreadFlags` ([Scheduler - Writing a Scheduler](../user/scheduler-plugging.md)) |
| `COSMOS0002` | The packet seam: every public type in the `Cosmos.Kernel.System.Network.Protocols` subtree (`EthernetPacket` and `InternetPacket` at its root, then the `Arp`, `Dns`, `IPv4`, `IPv4.Dhcp`, `Tcp` and `Udp` packet types), plus the members of three stable types in `Cosmos.Kernel.System.Network` that transmit, inject or return packets: `NetworkStack.Send`/`HandlePacket`, `UdpClient.Send`/`ReceivePacket` and `IcmpClient.Send`/`ReceivePacket` ([Network - Crafting packets](../user/network.md#crafting-packets)) |
| `COSMOS0003` | The driver kit seam: every type in `Cosmos.Kernel.HAL.DriverKit` (`Driver`, `DriverAttribute`, `DeviceBinding`, `DeviceNode`, `DriverRegistry`, the probe and detach types), `Cosmos.Kernel.HAL.DriverKit.Resources` (`DeviceResource`, `RegisterWindow`, `DeviceRegion`, `DmaBuffer` and their vocabulary), `Cosmos.Kernel.HAL.DriverKit.Interrupts` (`InterruptSource`, `InterruptHandle`, `InterruptHandler`, `InterruptContext`, `InterruptTrampoline`), `Cosmos.Kernel.HAL.DriverKit.Threading` (`DeviceLock`, `DeviceLockScope`, `DeviceEvent`, `DriverThread`, `WorkItem`), `Cosmos.Kernel.HAL.Devices.Display` (the display kind: `IDisplay`, `DisplayMode`, `DisplaySink` and the display facets `IDisplayModes` and `IHardwareCursor`), `Cosmos.Kernel.HAL.Devices.Input` (the keyboard and pointer kinds: `IKeyboard`, `KeyboardLeds`, `KeyboardSink`, `IPointer`, `PointerButtons`, `PointerSink`), `Cosmos.Kernel.HAL.Devices.Network` (the network kind: `INetworkInterface`, `NetworkSink`, but not the stable `MacAddress`), `Cosmos.Kernel.HAL.Devices.Storage` (the block device facet `IRemovableMedia`, but not the stable `IBlockDevice`), `Cosmos.Kernel.HAL.DriverKit.Buses.Synthetic` (the test bus), `Cosmos.Kernel.HAL.DriverKit.Buses.Platform` (the platform bus kind: `PlatformIdentity`, `PlatformMatch`), `Cosmos.Kernel.HAL.DriverKit.Buses.Ps2` (the PS/2 bus kind: `Ps2Port`, `Ps2Identity`, `Ps2Match`, `Ps2Access`, `Ps2Controller`), `Cosmos.Kernel.HAL.DriverKit.Buses.Pci` (the PCI bus kind: `PciIdentity`, `PciMatch`, `PciAccess`, `PciBar`, `PciHostAccess`, `PciFunctionDescription`), `Cosmos.Kernel.HAL.DriverKit.Buses.Virtio` (the virtio bus kind: `VirtioIdentity`, `VirtioMatch`, `VirtioDeviceType`, `VirtioAccess`, `VirtioTransport`, `Virtqueue`, `VirtqueueLayout`, `VirtqueueDescriptorFlags`, `VirtioInterruptStatus`) and `Cosmos.Kernel.HAL.DriverKit.Buses.Usb` (the USB bus kind: `UsbIdentity`, `UsbMatch`, `UsbAccess`, `UsbBus`, `UsbHostController`, `UsbDevice`, `UsbPipe`, `UsbEndpoint`, `UsbSetupPacket`, `UsbReportHandler`, `UsbHubProtocol`, `UsbClassCode` and the enums `UsbSpeed`, `UsbEndpointType`, `UsbRequestType`, `UsbStandardRequest`, `UsbDescriptorType` and `UsbTransferStatus`); and, under the same id outside the HAL, `ICanvas3DFactory` in `Cosmos.Kernel.System.Graphics.Rendering3D`, the ring-defined facet a display implements when it renders 3D ([Writing a Driver](../user/drivers.md)) |
| `COSMOS0004` | The members that move a thread between CPUs: `ThreadAffinity` in `Cosmos.Kernel.System.Threading` and the setter of `KernelCpus.DefaultAffinity`, experimental until the collector stops every CPU (SMP phase 4), since until then a thread away from CPU 0 must not allocate; the reads beside them (`KernelCpus`, `CpuSet`, `KernelThreadInfo.Affinity` and `IdealCpu`) are stable ([CPU affinity and load balancing](sched-concepts/cpu-affinity.md)) |

The driver kit seam has two guards of its own, because a driver is the one consumer the policy expects outside the tree. A project that declares `<CosmosDriverAssembly>true</CosmosDriverAssembly>` is held to the surface a third party gets: the layer analyzer treats it as a User assembly whatever its name, judged on the types and members its code names (from `Cosmos.Kernel.System` and `Cosmos.Kernel.HAL`, nothing lower), `NAOT0008` forbids `[UnsafeAccessor]` and `[UnsafeAccessorType]` in it, and `NAOT0009` forbids any referenced `Cosmos.*` assembly granting it internals. The tree-wide half of that last rule is the `CosmosForbidDriverAssemblyGrants` target in `Directory.Build.targets`, which fails any project whose `InternalsVisibleTo` names an assembly listed in `CosmosDriverAssemblyNames` (`Directory.Build.props`), the list every driver assembly in the tree joins. Today it names `Cosmos.Kernel.Drivers`, the package the shipped drivers live in (the PCI host and PCI Express root port drivers, the Intel E1000E driver, the virtio PCI and MMIO transport drivers, the virtio-net and virtio-input drivers, the virtio-gpu, VMware SVGA II, AMD DCN 3.1.5 and Intel integrated graphics display drivers, the AHCI, NVMe and virtio-blk storage drivers, the HD Audio driver, the xHCI, EHCI and OHCI host controller, USB hub, HID boot keyboard, HID boot mouse and USB mass storage drivers, and the 8042, PS/2 keyboard and PS/2 mouse drivers, twenty-five in all, which every kernel gets through `Cosmos.Kernel`; the virtio-blk driver's move from the Drivers suite's library changed nothing but its namespace), and the Drivers suite's library, `Cosmos.Kernel.Tests.Drivers.Library`; both are built under that property, so the compiler is the proof that each calls only what a kernel author can call. `Cosmos.Kernel.Drivers` tracks its own surface in `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt`, without the `[COSMOS0003]` prefix, because its drivers derive from the experimental kit but are not themselves experimental. That surface is only the driver classes the generated manifest constructs; nothing in the assembly is meant for a kernel to call, so the rest is internal, granted to the suites that read driver state back, and the assembly is left out of the API reference. The other guard is the `CosmosGuardHalPromotion` target in the HAL project, which runs after its build, reads `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt`, and fails on any symbol line that carries neither the `[COSMOS0003]` prefix the analyzer writes for an `[Experimental]` symbol nor `*REMOVED*`, unless the line belongs to one of the stable device contracts its `_CosmosStableHalTypes` list names, `IBlockDevice` and `MacAddress`. Stability is marked on each type rather than by folder: a seam type that loses its attribute, which is how a promotion happens by accident, is a build error wherever it sits, and promoting a type for real is a deliberate change of that list.

---

## Behaviour when a feature is compiled out

Every feature switch (`CosmosEnableStorage`, `CosmosEnableMouse` and the rest) can leave a ring manager with no subsystem behind it. One rule decides what its members do then:

| Kind of member | Behaviour with the feature off |
|----------------|--------------------------------|
| A read that can express "nothing here" | Returns the honest answer: `0`, `null`, `false`, an empty list, an invalid handle |
| A `Try` method, or any member whose `bool` already means "it did not happen" | Returns `false` |
| Anything else | Throws `InvalidOperationException` naming the switch to set |

The reads answer so a kernel can branch on them, and `KernelFeatures` answers the compile-time question directly. The actions throw because the alternative is a silent no-op, which reads as a bug in the kernel rather than a switch left off in its `.csproj`. The middle row is keyed on shape rather than on the `Try` prefix: `TimerManager.Cancel` and `AlarmManager.Cancel` already return `false` for a callback that was not pending, a compiled-out subsystem is one more way it was not pending, and a cleanup path should not have to check the switch before it can run.

Two members cannot follow the read half and say so in their XML docs: `KeyboardManager.Peek` and `ReadKey` return a non-nullable `KeyEvent`, so they have no value for "no key", and `ReadKey` would otherwise block on an interrupt no keyboard will raise.

---

## How a member reports failure

The compiled-out table is one case of a wider rule. A ring member has exactly one channel for saying it did not work, and which channel it is follows from the member's shape.

| The member is | It says so with |
|---------------|-----------------|
| A read that has an empty value of its own | that value: `0`, `null`, `false`, an empty list, an invalid handle |
| An operation that fails for reasons a caller can act on | a `bool`, spelled `Try` when it also has an `out` |
| An operation whose failures a caller must tell apart | an outcome enum, as `SchedulerDiagnostics.RequestKill` returns `ThreadKillResult` |
| Anything reached in a state a correct kernel cannot produce | an exception, documented with `<exception>` and never a bare `Exception` |

Four rules make that table usable.

**A `Try` does not throw for the failure its own bool carries.** `IVfsFileHandle` splits on exactly this: `TrySeek`, `TryFlush`, `TrySetAttr` and `TryStat` answer `false` for a handle that has been disposed, while `Read` and `Write` throw, because a byte count has no value that means "the handle is gone" rather than "no bytes moved". A `Try` that reaches a `Dictionary` lookup, an indexer or a `Dequeue` on the caller's behalf owns the argument and emptiness checks that would otherwise throw through it: `VfsManager.TryMount` guards the driver name the way `RegisterFileSystem` does, and `KeyboardManager.TryReadKey` takes the key with `TryDequeue`, one call whose own bool is the answer, rather than a `Count` test followed by a `Dequeue` that throws when the test was wrong.

**The shape decides, not the prefix.** The middle row of the compiled-out table already says this, and it applies here the same way. `IInodeOperations` spells the driver side of the VFS as plain verbs, `Lookup`, `Create`, `Mkdir`, `Rename`, next to an `IVfsDirectoryHandle` that spells the consumer side as `TryLookup`, `TryCreateFile`, `TryCreateDirectory`, `TryRename`. Both are `Try` members for every rule on this page. The naming split is worth keeping, because it marks which side of the VFS a reader is on, but it buys no exemption.

**Every nullable-reference `out` of a `Try` carries `[NotNullWhen(true)]`, and only where every true path assigns.** Without it each call site pays a `!` or a redundant `x != null`, and the redundancy is invisible: the compiler cannot tell a clause that guards a real hole from one that guards nothing. The attribute is checked at the declaring method's return points, but flow analysis is not interprocedural, so a method that forwards another's `out` needs that one annotated too: `FatInodeOperations.Create` cannot prove its own postcondition until `FatSuperblock.AllocateDirectoryEntry` is annotated. Never put the attribute on an input parameter. It is legal and Roslyn honours it there, the way `string.IsNullOrEmpty` uses it, so it stops meaning "the out is populated" and starts asserting that the caller's argument was not null. `IVfsFileSystemType.TryFormat` shipped exactly that, four lines under a doc sentence saying `null` selects the driver's defaults.

**A sentinel that collides with a real value needs a second member that separates them.** `SchedulerDiagnostics.GetRunQueueCount` returns `0` for an empty queue and for a CPU id past the end, and that is honest because `CpuCount` states the range; adding a `TryGetRunQueueCount` beside it would be a third spelling of a question the ring already answers. `MacAddress.None` and a null `MacAddress` are two sentinels for one question, so the members that can return either say which and point at `NetworkAdapter.Ready`.

---

## Property or method

A value the ring holds is a property. An operation is a method. The surface already splits that way by a wide margin: 268 properties, 223 of them read-only, 34 carrying a setter and 11 an `init`, against three `Set` methods and two `Get` methods that hand back a stored value. The rule is worth writing down mostly for the things that look like they should force the method form and do not.

Work does not. `KernelConsole.Font`'s setter masks interrupts, takes the console lock, reallocates the cell grid, homes the cursor and repaints the canvas, and it is a property. Reaching the device does not either: `Canvas3D.Camera`'s setter calls a virtual hook that the VMware backend overrides to invalidate the device state derived from it. Nor does validation: `NetworkManager.Primary` throws `ArgumentException` for a handle naming no device, `TimerManager.Frequency` throws `ArgumentOutOfRangeException` for a frequency the tick source cannot divide to, and both are properties. Nor does a feature-switch guard, which is why `MouseManager.Sensitivity` throws from its setter for the same reason `TimerManager.Wait` throws and stays a property.

Three members earn the method form on the write side, each for something an assignment cannot express.

| Member | Why it is not a property |
|--------|--------------------------|
| `MouseManager.SetPosition(x, y)` | Two coordinates that must land together, then clamp against each other |
| `MouseManager.SetScreenSize(width, height)` | The same, and it re-clamps the pointer into the new bounds |
| `KeyboardManager.SetLayout(layout)` | The two halves cannot share a type. The read is honestly `KeyboardLayout?`, null until a keyboard registers and null for good with the feature compiled out, while a null layout would leave the interrupt path with nothing to decode with. Both forms refuse null at run time; only a non-nullable parameter also diagnoses it at compile time |

A get-only property does not oblige a `Set` twin, and the pairing of the two is the shape to look for. `TimerManager` held the surface's only one: a property to read the tick and a method to change it, which reads as an oversight rather than a decision, and which hid that the write was never checked. The device rejects a frequency it cannot divide to, its `SetFrequency` returned `void`, so `SetFrequency(5)` returned normally having done nothing. It is one property now, and the device says whether it took the value. `KeyboardManager` is the one pair left, and it is a method on both halves rather than half of each: since the write cannot become a setter, the read stays `GetLayout()` so the two spellings match.

The read side takes the same test. A property hands back a value the type already holds. A method is for a read that computes it (`TcpPacket.GetFlags` builds a string, `TrueTypeFont.GetMaxAdvance` measures every printable character), allocates on every call (`IcmpPacket.GetIcmpData` and `UdpPacket.GetUdpData` each copy the payload out of the frame), or takes a parameter that selects which value (`NetworkManager.GetAdapter(index)`, `SchedulerDiagnostics.GetRunQueueCount(cpuId)`, `TrueTypeFont.GetAscent(sizePx)`).

Those two tests cut across the array-returning reads, which is worth saying because "it returns an array" is not the test. `Font.Data`, `Image.RawData`, `EthernetPacket.RawData`, `TcpOption.Data`, `DhcpOption.Data` and `DnsAnswer.Address` hand out an array the type stores, and they are properties. `IcmpPacket.GetIcmpData` and `UdpPacket.GetUdpData` build a fresh copy per call, and they are methods; `UdpData` was a property doing exactly that until it was renamed, so `packet.UdpData[i]` in a loop copied the whole payload once per iteration. `Canvas.GetBuffer` is the single array read that is a method for a value the type stores, and it is one because assigning `Canvas.Mode` replaces that array under a caller already holding it, so the call form says to ask again after a mode change. `.editorconfig` sets CA1819 to `warning`, which would move all of them; this rule is the narrower one and the six properties stay.

An `out` parameter is not a third option. `GetGcStats`, on the memory facade now named `MemoryDiagnostics`, handed back two collector counters that way, among five properties, and splitting them cost nothing: they are two fields the collector writes at different moments with no lock across them, so the out-method never gave a caller a consistent pair either. `TrueTypeFont.GetLineMetrics(sizePx, out ascent, out descent, out lineGap)` keeps its group because the three values come out of one scaled read of the font's vertical metrics, and a caller wanting two of them would otherwise pay for it twice. Every other `out` on the surface belongs to a `Try` member, which the failure table above already owns.

Two rules on overload sets, both about the ring not making the obvious spelling the wrong one.

**A `bool` that switches what a member produces is a second spelling, not an option.** `Log.WriteNumber(x, hex: true)` printed exactly what `Log.WriteHex(x)` prints, no call site anywhere passed it, and the parameter is gone. `WriteHex` and `WriteHexWithPrefix` are the ring's one answer for hex, split on the only distinction that is a real question.

**A `params` overload takes a `ReadOnlySpan`, not an array.** `Log` promises allocation-free writes for strings and numbers, and `Log.Write("text")` bound to `Write(params object?[])`, which allocates an array for its single argument; the plug layer paid that on every `Monitor` acquire and release, which is every `lock` in BCL code. `params ReadOnlySpan<object?>` is the same call at every site and the compiler builds the list on the stack, so the allocation is gone for every argument count rather than for the one a typed twin would have covered. What remains is the box around a value type, and the fix for that is the typed overload at the call site: `Log.WriteNumber(n)`, not `Log.Write(n)`.

---

## Naming

Two rules carry weight; the rest of this section records what they decided and what they deliberately left alone.

**A ring or seam type must be nameable without a using-alias.** `ImplicitUsings` is on repo-wide, so `System`, `System.Collections.Generic`, `System.IO`, `System.Linq`, `System.Net.Http`, `System.Threading` and `System.Threading.Tasks` are in scope in every kernel file whether or not the author asked for them. A public Cosmos type whose simple name matches one of theirs is not a naming preference, it is a compile error in the reader's file. The scheduler seam shipped two: `Thread` and `ThreadState`. The sample under [Attaching state](../user/scheduler-plugging.md#attaching-state) is three lines of hook signatures, and compiled against the ring it produced three `CS0104: 'Thread' is an ambiguous reference between 'Cosmos.Kernel.Core.Scheduler.Thread' and 'System.Threading.Thread'`. The tree had already voted with its hands: eleven first-party files carried twelve alias lines, eight writing `using SchedThread =`, two `using SchedulerThread =` and one `using SchedThreadState =`, and the in-tree example policy that [the plugging guide](../user/scheduler-plugging.md#round-robin) points at as "exactly as a user policy would" needed `using Thread =` on its third line to compile. They are `SchedulerThread` and `SchedulerThreadState` now, with `ThreadFlags` following them so the family stays one family, and all twelve aliases are deleted rather than rewritten.

The name the obvious fix reaches for was the wrong one. `KernelThread` collides with nothing the compiler can see, and that is the problem: the ring already ships `KernelThreadInfo` and `KernelThreadState` in `Cosmos.Kernel.System.Diagnostics` as the projection of the seam type, so `KernelThread.State` would return `Core.Scheduler.ThreadState` while `KernelThreadInfo.State` returned `Diagnostics.KernelThreadState`, and a reader pairing the two would be wrong with nothing to tell them so. A silent confusion is worse than the loud one it replaces. `SchedulerThread` matches its namespace, matches what nine files chose unprompted, and leaves the `KernelThread*` pair unambiguously the ring's half.

The other three colliding simple names on the seam are `Monitor`, `Mutex` and `SpinLock`. All three are internal, so they cost a first-party alias and nothing on the ring.

The `KernelThreadInfo` and `KernelThreadState` pair set the pattern a later type followed, and that type is the one case where two Cosmos types share a simple name on purpose. `CpuSet`, the set of CPUs a thread may run on, is needed on both sides: the seam's `SchedulerThread.Affinity` and `IScheduler.SelectCpu` hold and receive it, and the ring's `KernelCpus`, `ThreadAffinity` and `KernelThreadInfo` hand it to a kernel. A kernel that has not acknowledged the seam may not be made to name a Core type, a stable ring member may not return one marked `COSMOS0001`, and the seam may not name a ring type (the layer order forbids it), so there are two: `Cosmos.Kernel.Core.Scheduler.CpuSet` on the seam, under `COSMOS0001`, and `Cosmos.Kernel.System.Threading.CpuSet` on the ring, stable, with the same members and an internal conversion between them. A policy author and a kernel author each see one type, and the layer rule stays as it is, with no per-type exception in the analyzer.

**A member does not repeat its declaring type.** `Image.Depth` was the graphics namespace's fourth spelling of one concept, beside `Mode.ColorDepth`, `Canvas`'s `colorDepth` parameter and `Image`'s own constructor parameter `color`, which named a depth in a namespace where `color` otherwise means a `System.Drawing.Color`. Both are `ColorDepth` now. Three members keep a repetition because it earns its place:

| Member | Why the repetition stays |
|--------|--------------------------|
| `Canvas3D.DrawLine3D` | `Canvas3D` inherits `Canvas.DrawLine(Color, int, int, int, int)`, so both are callable on one object. The suffix says which coordinate space the call is in; dropping it leaves two same-named line operations separated only by argument types |
| `ColorDepth.ColorDepth4` .. `ColorDepth32` | The repetition only shows in qualified position, where it is unambiguous. `Bpp4`..`Bpp32` would drop the word "depth", abbreviate against the .NET guidelines, and collide in the reader's head with the `bytesPerPixel` in six files and the `BitsPerPixel` in three. Gen2 spells them the same way |
| `PCScreenFont.DefaultFont` | `PCScreenFont.Default` is taken by the nested constant holder, and the word is a contract rather than a spelling: `Sdk.props` emits `Cosmos.Kernel.System.Graphics.Fonts.DefaultFont` as a runtime host configuration option keyed to the `CosmosDefaultFont` property, and the embedded resource is `DefaultFont.psf` |

**One value gets one word.** Storage says `Sector`: `StartSector`, `SectorCount`, `newStartSector` across `Gpt`, `Mbr`, `Partition` and `PartitionManager`. `Ebr` said `Lba`, and section 07 sharpened it into a single signature carrying both, `TryAddLogical(device, extendedStartLba, extendedSectorCount, systemId, sectorCount, out startSector)`, whose own `<param>` for the out described it as "Absolute LBA". The parameters are `extendedStartSector` and `newStartSector` now. FAT and GPT keep `Lba` where it names a field the on-disk format names that way (`FatStartLba`, `PrimaryHeaderLba`): the rule is one word per value, not one word per assembly.

The VFS stat structs spell the C abbreviations out under the same rule. `VfsStatFs.MaxNameLength` takes the word `IVfsSuperblock.MaxNameLength` already used for the same value, `VfsStat.InodeNumber` the one `Ext2Inode` uses, and the times are `AccessTime`, `ModificationTime` and `ChangeTime`, as `System.Formats.Tar` names them. Two values that look alike keep two words: `VfsStat.PreferredBlockSize` is `st_blksize`, the preferred I/O size (a sector on FAT), while `VfsStatFs.BlockSize` is `f_bsize`, the unit `Blocks` and `FreeBlocks` count in (a cluster on FAT). `VfsStat` has no `BlockSize`, because `Blocks * BlockSize` would read as a byte count there and is not one on ext2, whose `st_blocks` counts 512-byte units. Each field's doc keeps its POSIX name.

**A member does not take the BCL's name for a different type.** `IPConfig.IPAddress` returned a `Cosmos.Kernel.System.Network.IPv4.Address` in a file where `System.Net.IPAddress` is in scope and used, and [Network](../user/network.md) showed both meanings fifteen lines apart. It is `IPConfig.Address` now, matching `EndPoint.Address` and reading as one triple beside `SubnetMask` and `DefaultGateway`.

**`Initialize`, not `Init`.** 63 members across the four assemblies spelled it in full, and one member on the tracked surface abbreviated it. The layout base class's `InitKeys` was a protected abstract with seven overrides, implemented by any kernel writing its own keyboard layout, so it is `KeyboardLayout.InitializeKeys`; the abbreviation survives on six internal helpers in `Cosmos.Kernel.Core` that the ring does not govern. An abstract member cannot be bridged with `[Obsolete]`, which makes the rename free while `Shipped` is empty and unfixable afterwards.

**A tracked type declares a namespace its own assembly owns.** `MacAddress` (then `MACAddress`) once declared `Cosmos.Kernel.HAL.Devices.Network` from `Cosmos.Kernel.HAL.Interfaces`, a namespace that belonged to `Cosmos.Kernel.HAL`. Nothing failed to compile, because a namespace is not a reference boundary, but the published API tree showed a `Cosmos.Kernel.HAL` branch for a type another package shipped. The device contracts have since moved into `Cosmos.Kernel.HAL` itself, and each declares the namespace of its folder there, beside the other types of its device category: `IBlockDevice` in `Cosmos.Kernel.HAL.Devices.Storage` and `MacAddress` in `Cosmos.Kernel.HAL.Devices.Network`. `SoftwareTimer` sat in `Cosmos.Kernel.HAL.Platform` beside the tick source that drives it, the one public type in a namespace otherwise internal; it is the ring's own handle in `Cosmos.Kernel.System.Timers` now, over a registry entry that stays internal beside the tick source. The internal `INetworkDevice` moved to `Cosmos.Kernel.System.Network`, beside the only stack that drives one. A namespace is part of what a release freezes, so such a move is free while `PublicAPI.Shipped.txt` is still empty and a breaking change afterwards.

**`Info` is a snapshot, `Diagnostics` the view a kernel reads it through.** In `Cosmos.Kernel.System.Diagnostics` an `Info` type is a readonly struct copied out of a live object in one unlocked read: `DeviceNodeInfo`, `DeviceOfferInfo`, `PublishedDeviceInfo`, `KernelThreadInfo`, and `DriverInfo` for one entry of the driver manifest. A `Diagnostics` type is the static diagnostic view of one subsystem, handing out those snapshots where it has any: `DriverDiagnostics`, `SchedulerDiagnostics` and `MemoryDiagnostics`. A view is not necessarily read-only: `SchedulerDiagnostics.RequestKill` and `MemoryDiagnostics.Collect` act. The three views carried the `Info` suffix too until it was given one meaning, and the driver snapshot needed an extra word in its name only because the view held the plain one. `Log` keeps its name: it writes, so it is neither a view nor a snapshot.

Two things this section looked at and left alone. `Manager` means the ring's entry point for a subsystem, not that the type holds the subsystem's state: `AlarmManager` forwards to an implementation internal to `Cosmos.Kernel.Core` and is defended above on exactly that ground, so `PartitionManager` being stateless beside `Gpt`, `Mbr` and `Ebr` is the suffix working, not failing. And two ring types are nested in the type that produces them, `KeyEvent.KeyEventType` and `PartitionManager.PartitionLocation`; rule 1 governs whether a type is public, not where it is declared, and a name that is meaningless apart from its producer is where nesting belongs. `VfsMount` was a third, nested in `VfsManager`. It is top-level now, beside `VfsManager` in `Cosmos.Kernel.System.FileSystem`, because that namespace holds the whole VFS and every other type the manager hands out (`IVfsFileHandle`, `IVfsDirectoryHandle`, `VfsStat`, `VfsStatFs`) was already top-level there.

---

## The declared surface

Projects opt in with `<CosmosTrackPublicApi>true</CosmosTrackPublicApi>` in their `.csproj` (wired in `Directory.Build.props`). That covers `Cosmos.Kernel.System`, `Cosmos.Kernel.Core`, `Cosmos.Kernel.HAL` and `Cosmos.Kernel.Drivers`.

The API site publishes those same four projects and no others: `docs/docfx.json` lists them, and an assembly that is not tracked is not published. The two lists drifted apart once already, which put `Cosmos.Kernel.Boot.Limine`'s 28 public types and `Cosmos.Kernel.Debug`'s one on the site under a policy that calls both internal, alongside two entries that emitted nothing only because they happen to declare no public type at all.

The rule points one way. An untracked assembly with public types left in it is not a reason to publish it; it is the backlog the last row of the policy table describes.

That backlog is not only what `Cosmos.Kernel` drags in. `Cosmos.Sdk` gives every kernel a direct `PackageReference` to `Cosmos.Kernel.Core.X64` or `Cosmos.Kernel.Core.ARM64` by architecture, so a kernel's completion list carries 13 public types on x64 (`ApicManager`, `Idt`, `IoApic`, `LocalApic`, `DeviceMapper` and the ACPI MADT records) and 7 on arm64 (the `GIC` family plus `AcpiGic` and `DeviceMapper`), reaching the user without passing through the aggregator at all. `Cosmos.Kernel.HAL.X64` and `Cosmos.Kernel.HAL.ARM64` have none, so the arch tier is half clean already.

An opted-in project references [Microsoft.CodeAnalysis.PublicApiAnalyzers](https://github.com/dotnet/roslyn-analyzers/blob/main/src/PublicApiAnalyzers/PublicApiAnalyzers.Help.md), which requires every `public` symbol to appear in one of two files next to the `.csproj`:

| File | Contents |
|------|----------|
| `PublicAPI.Shipped.txt` | The surface of the last release. Frozen: it only changes when a release is cut. |
| `PublicAPI.Unshipped.txt` | Surface added, changed, or removed since then. Emptied into `Shipped` at release time. |

Two diagnostics enforce the contract, both raised as build errors:

| Rule | Meaning |
|------|---------|
| `RS0016` | A public symbol exists in code but is not declared in either file. |
| `RS0017` | A declared symbol no longer exists in code. |

The effect is that any change to the public surface, deliberate or accidental, must land in the same commit as a diff of `PublicAPI.Unshipped.txt`, where the review can see it.

Three categories stay out of the files, the first two through `.editorconfig` overrides that set `RS0016`/`RS0017` to `none` under their paths:

- The vendored directories under `Cosmos.Kernel.System/ThirdParty/` (`SharpZipLib`, the BigGustave PNG decoder, the LunarFonts TrueType rasterizer, the Brotli tables). The exemption is what let that cleanup happen without churning the declared surface; all four trees are `internal` throughout now, so it currently exempts nothing and stays as the standing rule for the next vendored tree.
- The generated `KernelVersion.g.cs` that carries `Kernel.VersionString`: the declared-API format records constant values, and this one changes with every version stamp.
- `internal` symbols, including everything exposed to the test kernels through `InternalsVisibleTo`.

### Changing the public API

1. Make the code change. The build now fails with `RS0016` or `RS0017`.
2. Run `make api` from the repository root. It rebuilds the tracked projects and applies the analyzer's code fixes to `PublicAPI.Unshipped.txt`. The IDE quick fix ("Add to public API") on each diagnostic is equivalent.
3. Commit the txt diff together with the code.

Removing or changing a symbol that already shipped is recorded as a `*REMOVED*` line in `Unshipped`, which is exactly what it is: a breaking change, visible as such in the PR. Before the first release, while `Shipped` is empty, a removal simply drops the line.

The code fix inserts a new line in sorted position and never touches the lines already there, so the file's order is whatever the last hand that edited it left behind. Its comparer is `OrdinalIgnoreCase` with an `Ordinal` tie-break, which is not what any shell sort does: a `LC_ALL=C sort` once ran over `Cosmos.Kernel.System/PublicAPI.Unshipped.txt` and left 19 lines the code fix would never have placed there, including the six `abstract` and four `const` entries that belong at the top. No analyzer reads line position, so nothing reported it and nothing will. Sort with the analyzer's own comparer, or leave the file to the code fix:

```
python3 -c "p='src/Cosmos.Kernel.System/PublicAPI.Unshipped.txt'; L=open(p).read().split(chr(10)); L=[l for l in L if l]; open(p,'w').write(chr(10).join([L[0]]+sorted(L[1:],key=lambda s:(s.upper(),s)))+chr(10))"
```

---

## Package validation

The same `CosmosTrackPublicApi` flag enables [NuGet package validation](https://learn.microsoft.com/en-us/dotnet/fundamentals/package-validation/overview) on the project, and `Directory.Build.props` holds the baseline knob:

```xml
<CosmosApiBaselineVersion></CosmosApiBaselineVersion>
```

The property is empty until the first Gen3 release is published on NuGet.org. Once it is pinned to that version, two guards activate on their own:

- `PackageValidationBaselineVersion` makes every pack compare the package against the baseline release and fail on binary breaking changes.
- The `API compatibility guard` step in `release.yml` downloads the baseline package from NuGet.org and runs [Microsoft.DotNet.ApiCompat.Tool](https://learn.microsoft.com/en-us/dotnet/fundamentals/apicompat/global-tool) against the freshly built one, as a final gate before publishing.

An intentional breaking change is recorded in a `CompatibilitySuppressions.xml` next to the project (`dotnet pack /p:ApiCompatGenerateSuppressionFile=true` generates it), so it too becomes a reviewable diff.

---

## Versioned docs

The docs site at the root of `gh-pages` follows the main branch: it is the dev documentation, rebuilt by `build-docs.yml` on every docs push. Releases get frozen copies next to it, published by the `publish-docs` job of `release.yml` when a `v*` tag is pushed:

| Path | Contents |
|------|----------|
| `/` | Dev docs, follows main. |
| `/vX.Y.Z/` | The docs as built from tag `vX.Y.Z`, never rebuilt. |
| `/latest/` | Alias of the newest release, stable URL for external links. |
| `/versions.json` | The release list, newest first, plus the `latest` marker. |

The version dropdown in the site navbar comes from `docs/templates/custom/public/main.js`. It reads `versions.json`, lists `dev` plus every release, and keeps the reader on the same page across versions when the page exists there. It only appears once `versions.json` exists, i.e. after the first tagged release; until then the site behaves exactly as before.

The dev deploys use `keep_files: true` so they never wipe the `v*/` folders, at the cost of deleted dev pages lingering on the branch until overwritten.

---

## Release checklist

What cutting a release changes in this system:

1. Tag `vX.Y.Z`. CI builds the packages, runs the API compatibility guard, publishes to NuGet.org, and freezes `/vX.Y.Z/` docs.
2. Move the contents of `PublicAPI.Unshipped.txt` into `PublicAPI.Shipped.txt` (drop the `*REMOVED*` pairs), leaving `Unshipped` empty.
3. Set `CosmosApiBaselineVersion` in `Directory.Build.props` to `X.Y.Z` so the next cycle validates against this release.
