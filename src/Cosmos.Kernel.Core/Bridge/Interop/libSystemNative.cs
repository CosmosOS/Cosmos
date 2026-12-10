using System.Diagnostics;
using System.Runtime.InteropServices;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.Core.Scheduler;
using SysThread = System.Threading.Thread;

namespace Cosmos.Kernel.Core.Bridge.Interop;

internal static unsafe partial class libSystemNative
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessCpuInformation
    {
        internal ulong _lastRecordedCurrentTime;
        internal ulong _lastRecordedKernelTime;
        internal ulong _lastRecordedUserTime;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetCpuUtilization")]
    internal static unsafe double SystemNative_GetCpuUtilization(ProcessCpuInformation* previousCpuInfo)
    {
        // This is a public native ABI entry point: a malformed caller must
        // not be able to dereference a null state pointer in the kernel.
        if (previousCpuInfo == null || SchedulerManager.Threads is null)
        {
            return 0.0;
        }

        ulong currentTime = GetMonotonicNs();
        ulong busyTime = SchedulerManager.GetBusyCpuTimeNs();

        ulong lastTime = previousCpuInfo->_lastRecordedCurrentTime;
        ulong lastBusy = previousCpuInfo->_lastRecordedUserTime;

        // First call: seed snapshot only.
        if (lastTime == 0)
        {
            previousCpuInfo->_lastRecordedCurrentTime = currentTime;
            previousCpuInfo->_lastRecordedUserTime = busyTime;
            previousCpuInfo->_lastRecordedKernelTime = 0;
            return 0.0;
        }

        // Window too short for meaningful sample (< 5 ticks at 10 ms quantum).
        // Leave snapshot untouched so the next call sees a longer window.
        if (currentTime <= lastTime || currentTime - lastTime < 50_000_000UL)
        {
            return 0.0;
        }

        double utilization = 0.0;
        if (busyTime >= lastBusy)
        {
            // Convert before multiplying by CPU count: an unsigned integer
            // product can wrap after long uptimes or across large samples.
            double availableCpuTime = (double)(currentTime - lastTime) * SchedulerManager.CpuCount;
            ulong busyElapsed = busyTime - lastBusy;
            if (availableCpuTime > 0.0 && busyElapsed > 0)
            {
                utilization = (double)busyElapsed * 100.0 / availableCpuTime;
                if (utilization > 100.0)
                {
                    utilization = 100.0;
                }
            }
        }

        previousCpuInfo->_lastRecordedCurrentTime = currentTime;
        previousCpuInfo->_lastRecordedUserTime = busyTime;
        previousCpuInfo->_lastRecordedKernelTime = 0;
        return utilization;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_SchedGetCpu")]
    internal static int SystemNative_SchedGetCpu()
    {
        return (int)SchedulerManager.GetCurrentCpuId();
    }

    /// <summary>
    /// Smallest honored thread stack — CoreCLR's arbitrary minimum for
    /// stack-size settings (RhConfig.cpp), standing in for PTHREAD_STACK_MIN
    /// in upstream's pal_threading.c. Requests below CoreLib's 128KB
    /// MinExecutionStackSize are still honored, like upstream on Linux:
    /// EnsureSufficientExecutionStack then throws on that thread.
    /// </summary>
    private const nuint MinStackSize = 64 * 1024;

    /// <summary>Stack sizes are rounded up to whole pages.</summary>
    private const nuint StackSizeAlignment = 4096;

#if ARCH_X64
    [LibraryImport("*", EntryPoint = "_native_x64_get_code_selector")]
    [SuppressGCTransition]
    private static partial ulong GetCurrentCodeSelector();
#endif

    /// <summary>
    /// Backs CoreLib's <c>Interop.Sys.CreateThread</c> P/Invoke. Upstream
    /// <c>Thread.CreateThread</c> resolves the stack size itself — the
    /// constructor's <c>maxStackSize</c>, or <c>RhGetDefaultStackSize</c> when
    /// unset — and passes it here, so honoring
    /// <c>new Thread(start, maxStackSize)</c> needs no access to Thread's
    /// private StartHelper. A plug of <c>Thread.CreateThread</c> could not
    /// reach that field: an <c>UnsafeAccessor</c> rejects a byref return of a
    /// field whose type is inaccessible, so the seam runs here, below it.
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "SystemNative_CreateThread")]
    internal static int SystemNative_CreateThread(IntPtr stackSize, delegate* unmanaged<IntPtr, IntPtr> startAddress, IntPtr parameter)
    {
        // startAddress (CoreLib's ThreadEntryPoint) is unused: threads start at
        // ThreadNative.EntryPointStub and the scheduler's InvokeCurrentThreadStart
        // runs CoreLib's StartThread with the GCHandle<Thread> parameter itself.
        _ = startAddress;

        if (!SchedulerManager.IsRunning)
        {
            // Same behavior as before the scheduler existed: report success,
            // the thread simply never runs.
            return 1;
        }

        nuint size = ((nuint)stackSize + (StackSizeAlignment - 1)) & ~(StackSizeAlignment - 1);
        if (size < MinStackSize)
        {
            size = MinStackSize;
        }

        using (InternalCpu.DisableInterruptsScope())
        {
            // Create scheduler thread with SchedulerThreadFlags.Managed set.
            // SchedulerManager.InvokeCurrentThreadStart evaluates it to
            // call the managed startup or not.
            SchedulerThread thread = new SchedulerThread
            {
                Id = SchedulerManager.AllocateThreadId(),
                CpuId = 0,
                State = SchedulerThreadState.Created,
                Flags = SchedulerThreadFlags.Managed,
                // CoreLib's handle in `parameter` lives only until the thread
                // reports itself started; the mechanism keeps its own for the
                // thread's whole life, so a kill can reach the managed side.
                _managedThread = new GCHandle<SysThread>(GCHandle<SysThread>.FromIntPtr(parameter).Target)
            };

            nuint entryPoint = (nuint)(delegate* unmanaged<IntPtr, void>)&ThreadNative.EntryPointStub;
#if ARCH_X64
            ushort cs = (ushort)GetCurrentCodeSelector();
            thread.InitializeStack(entryPoint, cs, (nuint)parameter, size);
#elif ARCH_ARM64
            // ARM64: no code selector needed, use 0.
            thread.InitializeStack(entryPoint, 0, (nuint)parameter, size);
#endif
            SchedulerManager.CreateThread(0, thread);
            SchedulerManager.ReadyThread(0, thread);

            Serial.WriteString("[libSystemNative] Thread ");
            Serial.WriteNumber(thread.Id);
            Serial.WriteString(" scheduled, stack ");
            Serial.WriteNumber((ulong)size);
            Serial.WriteString(" bytes\n");
        }

        return 1;
    }

    // =========================================================================
    // libSystem.Native exports for the BCL assemblies Cosmos does not plug:
    // System.Net.Sockets, NetworkInformation and Primitives (socket addresses),
    // System.IO.MemoryMappedFiles, NativeLibrary. A kernel referencing them
    // (often through System.Net.Http, which XmlReader's URL resolver brings)
    // failed to link. Socket addresses work, in Linux's sockaddr layout (the
    // BCL is linux-x64's); the rest has no kernel service behind it and fails
    // as upstream's PAL does when the OS lacks it (pal_networking.c,
    // pal_io.c, pal_dynamicload.c).
    // =========================================================================

    // CoreLib's Interop.Error (PAL error codes, Interop.Errors.cs).
    private const int ErrorSuccess = 0;
    private const int ErrorEafnosupport = 0x10005;
    private const int ErrorEbadf = 0x10008;
    private const int ErrorEfault = 0x10015;
    private const int ErrorEinval = 0x1001C;
    private const int ErrorEnotsup = 0x1003D;

    // Address families: the PAL's (System.Net.Sockets.AddressFamily) and Linux's.
    private const int PalAfUnspec = 0;
    private const int PalAfUnix = 1;
    private const int PalAfInet = 2;
    private const int PalAfInet6 = 23;
    private const ushort LinuxAfUnspec = 0;
    private const ushort LinuxAfUnix = 1;
    private const ushort LinuxAfInet = 2;
    private const ushort LinuxAfInet6 = 10;

    // Linux sizes: sockaddr_in, sockaddr_in6, sockaddr_un, sockaddr_storage.
    private const int SockaddrInSize = 16;
    private const int SockaddrIn6Size = 28;
    private const int SockaddrUnSize = 110;
    private const int SockaddrStorageSize = 128;

    // --------------- socket addresses (Linux sockaddr layout) ---------------
    // sa_family: ushort at 0 (host order). sockaddr_in: port at 2 (network
    // order), address at 4. sockaddr_in6: port at 2, flowinfo at 4, address
    // at 8 (16 bytes), scope id at 24.

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetSocketAddressSizes")]
    internal static int SystemNative_GetSocketAddressSizes(int* ipv4SocketAddressSize, int* ipv6SocketAddressSize, int* udsSocketAddressSize, int* maxSocketAddressSize)
    {
        if (ipv4SocketAddressSize == null || ipv6SocketAddressSize == null || udsSocketAddressSize == null || maxSocketAddressSize == null)
        {
            return ErrorEfault;
        }

        *ipv4SocketAddressSize = SockaddrInSize;
        *ipv6SocketAddressSize = SockaddrIn6Size;
        *udsSocketAddressSize = SockaddrUnSize;
        *maxSocketAddressSize = SockaddrStorageSize;
        return ErrorSuccess;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetMaximumAddressSize")]
    internal static int SystemNative_GetMaximumAddressSize()
    {
        return SockaddrStorageSize;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetDomainSocketSizes")]
    internal static void SystemNative_GetDomainSocketSizes(int* pathOffset, int* pathSize, int* addressSize)
    {
        // This entry point has a void return, so malformed native callers
        // cannot receive an error code. Do not dereference missing outputs.
        if (pathOffset == null || pathSize == null || addressSize == null)
        {
            return;
        }

        // sockaddr_un: sun_family (2 bytes), then sun_path[108].
        *pathOffset = 2;
        *pathSize = 108;
        *addressSize = SockaddrUnSize;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetAddressFamily")]
    internal static int SystemNative_GetAddressFamily(byte* socketAddress, int socketAddressLen, int* addressFamily)
    {
        if (addressFamily == null)
        {
            return ErrorEfault;
        }

        *addressFamily = PalAfUnspec;
        if (socketAddressLen < 2)
        {
            return ErrorEinval;
        }

        if (socketAddress == null)
        {
            return ErrorEfault;
        }

        switch (*(ushort*)socketAddress)
        {
            case LinuxAfUnspec:
                *addressFamily = PalAfUnspec;
                return ErrorSuccess;
            case LinuxAfUnix:
                *addressFamily = PalAfUnix;
                return ErrorSuccess;
            case LinuxAfInet:
                *addressFamily = PalAfInet;
                return ErrorSuccess;
            case LinuxAfInet6:
                *addressFamily = PalAfInet6;
                return ErrorSuccess;
            default:
                return ErrorEafnosupport;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_SetAddressFamily")]
    internal static int SystemNative_SetAddressFamily(byte* socketAddress, int socketAddressLen, int addressFamily)
    {
        if (socketAddressLen < 2)
        {
            return ErrorEinval;
        }

        if (socketAddress == null)
        {
            return ErrorEfault;
        }

        ushort family;
        switch (addressFamily)
        {
            case PalAfUnspec:
                family = LinuxAfUnspec;
                break;
            case PalAfUnix:
                family = LinuxAfUnix;
                break;
            case PalAfInet:
                family = LinuxAfInet;
                break;
            case PalAfInet6:
                family = LinuxAfInet6;
                break;
            default:
                return ErrorEafnosupport;
        }

        *(ushort*)socketAddress = family;
        return ErrorSuccess;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetPort")]
    internal static int SystemNative_GetPort(byte* socketAddress, int socketAddressLen, ushort* port)
    {
        if (port == null)
        {
            return ErrorEfault;
        }

        *port = 0;
        if (socketAddressLen < 4)
        {
            return ErrorEinval;
        }

        if (socketAddress == null)
        {
            return ErrorEfault;
        }

        ushort family = *(ushort*)socketAddress;
        if (family != LinuxAfInet && family != LinuxAfInet6)
        {
            return ErrorEafnosupport;
        }

        *port = (ushort)(socketAddress[2] << 8 | socketAddress[3]);
        return ErrorSuccess;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_SetPort")]
    internal static int SystemNative_SetPort(byte* socketAddress, int socketAddressLen, ushort port)
    {
        if (socketAddressLen < 4)
        {
            return ErrorEinval;
        }

        if (socketAddress == null)
        {
            return ErrorEfault;
        }

        ushort family = *(ushort*)socketAddress;
        if (family != LinuxAfInet && family != LinuxAfInet6)
        {
            return ErrorEafnosupport;
        }

        socketAddress[2] = (byte)(port >> 8);
        socketAddress[3] = (byte)port;
        return ErrorSuccess;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetIPv4Address")]
    internal static int SystemNative_GetIPv4Address(byte* socketAddress, int socketAddressLen, uint* address)
    {
        if (address == null)
        {
            return ErrorEfault;
        }

        *address = 0;
        if (socketAddressLen < SockaddrInSize)
        {
            return ErrorEinval;
        }

        if (socketAddress == null)
        {
            return ErrorEfault;
        }

        if (*(ushort*)socketAddress != LinuxAfInet)
        {
            return ErrorEinval;
        }

        // The bytes as they are (network order), as upstream copies sin_addr.
        *address = *(uint*)(socketAddress + 4);
        return ErrorSuccess;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_SetIPv4Address")]
    internal static int SystemNative_SetIPv4Address(byte* socketAddress, int socketAddressLen, uint address)
    {
        if (socketAddressLen < SockaddrInSize)
        {
            return ErrorEinval;
        }

        if (socketAddress == null)
        {
            return ErrorEfault;
        }

        *(ushort*)socketAddress = LinuxAfInet;
        *(uint*)(socketAddress + 4) = address;
        return ErrorSuccess;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetIPv6Address")]
    internal static int SystemNative_GetIPv6Address(byte* socketAddress, int socketAddressLen, byte* address, int addressLen, uint* scopeId)
    {
        if (scopeId == null)
        {
            return ErrorEfault;
        }

        *scopeId = 0;
        if (socketAddressLen < SockaddrIn6Size || addressLen < 16)
        {
            return ErrorEinval;
        }

        if (socketAddress == null || address == null)
        {
            return ErrorEfault;
        }

        if (*(ushort*)socketAddress != LinuxAfInet6)
        {
            return ErrorEinval;
        }

        for (int i = 0; i < 16; i++)
        {
            address[i] = socketAddress[8 + i];
        }

        *scopeId = *(uint*)(socketAddress + 24);
        return ErrorSuccess;
    }

    /// <summary>
    /// The NativeAOT System.Net SocketAddressPal.Unix IPv6 setter. The matching
    /// getter above reads from Linux's sockaddr_in6 offsets: family at 0,
    /// address bytes at 8..23 and scope ID at 24..27. The public PAL uses
    /// exactly this ABI for IPAddress/IPv6 IPEndPoint serialization.
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "SystemNative_SetIPv6Address")]
    internal static int SystemNative_SetIPv6Address(byte* socketAddress, int socketAddressLen, byte* address, int addressLen, uint scopeId)
    {
        // Reject undersized buffers *before* touching the pointers. The
        // source is a caller-controlled 16-byte IPv6 address, not an arbitrary
        // C string; never read beyond its reported length.
        if (socketAddressLen < SockaddrIn6Size || addressLen < 16)
        {
            return ErrorEinval;
        }

        if (socketAddress == null || address == null)
        {
            return ErrorEfault;
        }

        // Set the family, IPv6 payload and interface scope; preserve the
        // caller's port/flowinfo fields just as the IPv4 setter preserves port.
        *(ushort*)socketAddress = LinuxAfInet6;
        for (int i = 0; i < 16; i++)
        {
            socketAddress[8 + i] = address[i];
        }

        *(uint*)(socketAddress + 24) = scopeId;
        return ErrorSuccess;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_PlatformSupportsDualModeIPv4PacketInfo")]
    internal static int SystemNative_PlatformSupportsDualModeIPv4PacketInfo()
    {
        return 0;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_InterfaceNameToIndex")]
    internal static uint SystemNative_InterfaceNameToIndex(byte* utf8NullTerminatedName)
    {
        // if_nametoindex: 0 for an unknown interface.
        return 0;
    }

    // Native sockaddr_in contains family (host order), port (network order)
    // and IPv4 octets (network order). Bounds checks precede all reads.
    private static bool TryReadIPv4Address(byte* bytes, int length, out uint address, out ushort port)
    {
        address = 0;
        port = 0;
        if (bytes == null || length < SockaddrInSize || *(ushort*)bytes != LinuxAfInet)
        {
            return false;
        }
        port = (ushort)((bytes[2] << 8) | bytes[3]);
        address = ((uint)bytes[4] << 24) | ((uint)bytes[5] << 16)
                | ((uint)bytes[6] << 8) | bytes[7];
        return true;
    }

    private static void WriteIPv4Address(byte* bytes, uint address, ushort port)
    {
        *(ushort*)bytes = LinuxAfInet;
        bytes[2] = (byte)(port >> 8);
        bytes[3] = (byte)port;
        bytes[4] = (byte)(address >> 24);
        bytes[5] = (byte)(address >> 16);
        bytes[6] = (byte)(address >> 8);
        bytes[7] = (byte)address;
        for (int i = 8; i < SockaddrInSize; i++)
        {
            bytes[i] = 0;
        }
    }

    // --------------- BSD sockets: IPv4 UDP via optional System bridge ---------------
    // TCP, IPv6 and socket-event operations remain unsupported.

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_Socket")]
    internal static int SystemNative_Socket(int addressFamily, int socketType, int protocolType, nint* socket)
    {
        if (socket == null)
        {
            return ErrorEfault;
        }

        *socket = -1;
        if (addressFamily != PalAfUnspec && addressFamily != PalAfUnix &&
            addressFamily != PalAfInet && addressFamily != PalAfInet6)
        {
            return ErrorEafnosupport;
        }

        // Reject malformed values before consulting the optional provider.
        // Only actual registered descriptors are handed back to CoreLib.
        if (socketType <= 0 || protocolType < 0)
        {
            return ErrorEinval;
        }

        // TCP stream endpoints are backed by the optional native TCP client
        // bridge. Connect is nonblocking; event ports and listen are not yet
        // provided, so CoreLib cannot assume ordinary BSD readiness semantics.
        if (addressFamily == PalAfInet && socketType == 1 &&
            (protocolType == 0 || protocolType == 6))
        {
            int tcpResult = NativeTcpSocketDescriptors.Open(out nint tcpDescriptor);
            *socket = tcpDescriptor;
            return tcpResult;
        }

        // UDP keeps its existing tested path. IPv6 and other socket types
        // remain unsupported rather than reporting an illusory success.
        if (addressFamily != PalAfInet || socketType != 2 ||
            (protocolType != 0 && protocolType != 17))
        {
            return ErrorEafnosupport;
        }

        int result = NativeSocketDescriptors.Open(out nint descriptor);
        *socket = descriptor;
        return result;
    }

    // Native kernel exports need to distinguish an explicitly invalid handle
    // from a nonnegative numeric handle for which no native service is active.
    // Live native UDP descriptors are instead looked up in the registry.
    private static int NativeSocketUnavailable(nint socket)
    {
        return socket < 0 ? ErrorEbadf : ErrorEnotsup;
    }

    // These exports mirror the bundled System.Native declarations. Registered
    // IPv4 UDP sockets are real Cosmos UDP clients. Unregistered handles and
    // unsupported TCP/IPv6 operations must never report false success.

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_Bind")]
    internal static int SystemNative_Bind(nint socket, int socketProtocolType, byte* socketAddress, int socketAddressLen)
    {
        if (socketProtocolType < 0 || socketAddressLen < 2)
        {
            return ErrorEinval;
        }
        if (NativeTcpSocketDescriptors.Contains(socket))
        {
            if (socketProtocolType != 0 && socketProtocolType != 6)
            {
                return ErrorEnotsup;
            }
            if (socketAddress == null) { return ErrorEfault; }
            if (!TryReadIPv4Address(socketAddress, socketAddressLen, out uint tcpAddress, out ushort tcpPort))
            {
                return ErrorEafnosupport;
            }
            return NativeTcpSocketDescriptors.Bind(socket, tcpAddress, tcpPort);
        }
        if (socketProtocolType != 0 && socketProtocolType != 17)
        {
            return ErrorEnotsup;
        }

        if (socketAddress == null)
        {
            return ErrorEfault;
        }

        if (!TryReadIPv4Address(socketAddress, socketAddressLen, out uint address, out ushort port))
        {
            return ErrorEafnosupport;
        }
        if (!NativeSocketDescriptors.Contains(socket))
        {
            return NativeSocketUnavailable(socket);
        }
        return NativeSocketDescriptors.Bind(socket, address, port);
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_Listen")]
    internal static int SystemNative_Listen(nint socket, int backlog)
    {
        if (backlog < 0)
        {
            return ErrorEinval;
        }

        return NativeSocketUnavailable(socket);
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_Accept")]
    internal static int SystemNative_Accept(nint socket, byte* socketAddress, int* socketAddressLen, nint* acceptedFd)
    {
        if (socketAddressLen == null || acceptedFd == null)
        {
            return ErrorEfault;
        }

        // Never expose an uninitialised native descriptor or address length
        // to the managed Accept wrapper on its error path.
        int capacity = *socketAddressLen;
        *socketAddressLen = 0;
        *acceptedFd = -1;
        if (capacity < 0)
        {
            return ErrorEinval;
        }

        if (capacity > 0 && socketAddress == null)
        {
            return ErrorEfault;
        }

        return NativeSocketUnavailable(socket);
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_Shutdown")]
    internal static int SystemNative_Shutdown(nint socket, int how)
    {
        // SocketShutdown.Receive=0, Send=1, Both=2.
        if (how < 0 || how > 2)
        {
            return ErrorEinval;
        }

        return NativeSocketUnavailable(socket);
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_Disconnect")]
    internal static int SystemNative_Disconnect(nint socket)
    {
        // Disconnect is supported only through the managed socket plug.
        return NativeSocketUnavailable(socket);
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_Connect")]
    internal static int SystemNative_Connect(nint socket, byte* socketAddress, int socketAddressLen)
    {
        if (socketAddressLen < 0)
        {
            return ErrorEinval;
        }

        if (socketAddressLen > 0 && socketAddress == null)
        {
            return ErrorEfault;
        }

        if (!TryReadIPv4Address(socketAddress, socketAddressLen, out uint address, out ushort port))
        {
            return ErrorEafnosupport;
        }
        return NativeTcpSocketDescriptors.Contains(socket)
            ? NativeTcpSocketDescriptors.Connect(socket, address, port)
            : NativeSocketDescriptors.Connect(socket, address, port);
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_Connectx")]
    internal static int SystemNative_Connectx(nint socket, byte* socketAddress, int socketAddressLen, byte* buffer, int bufferLen, int enableTfo, int* sent)
    {
        if (sent == null)
        {
            return ErrorEfault;
        }

        *sent = 0;
        if (socketAddressLen < 0 || bufferLen < 0 || (enableTfo != 0 && enableTfo != 1))
        {
            return ErrorEinval;
        }

        if ((socketAddressLen > 0 && socketAddress == null) || (bufferLen > 0 && buffer == null))
        {
            return ErrorEfault;
        }

        return ErrorEbadf;
    }


    /// <summary>
    /// The out-of-band mark query is part of the same NativeAOT socket PAL.
    /// Initialise the native output even when no BSD socket backend exists.
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetAtOutOfBandMark")]
    internal static int SystemNative_GetAtOutOfBandMark(nint socket, int* atMark)
    {
        if (atMark == null)
        {
            return ErrorEfault;
        }

        *atMark = 0;
        return ErrorEbadf;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetBytesAvailable")]
    internal static int SystemNative_GetBytesAvailable(nint socket, int* available)
    {
        if (available == null)
        {
            return ErrorEfault;
        }

        *available = 0;
        if (NativeTcpSocketDescriptors.Contains(socket))
        {
            int tcpResult = NativeTcpSocketDescriptors.GetBytesAvailable(socket, out int tcpCount);
            *available = tcpCount;
            return tcpResult;
        }
        if (!NativeSocketDescriptors.Contains(socket))
        {
            return ErrorEbadf;
        }
        int result = NativeSocketDescriptors.GetBytesAvailable(socket, out int count);
        *available = count;
        return result;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetPeerName")]
    internal static int SystemNative_GetPeerName(nint socket, byte* socketAddress, int* socketAddressLen)
    {
        if (!NativeSocketDescriptors.Contains(socket) && !NativeTcpSocketDescriptors.Contains(socket))
        {
            return GetUnimplementedSocketAddress(socketAddress, socketAddressLen);
        }
        return GetNativeSocketAddress(socket, socketAddress, socketAddressLen, peer: true);
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetSockName")]
    internal static int SystemNative_GetSockName(nint socket, byte* socketAddress, int* socketAddressLen)
    {
        if (!NativeSocketDescriptors.Contains(socket) && !NativeTcpSocketDescriptors.Contains(socket))
        {
            return GetUnimplementedSocketAddress(socketAddress, socketAddressLen);
        }
        return GetNativeSocketAddress(socket, socketAddress, socketAddressLen, peer: false);
    }

    private static int GetNativeSocketAddress(nint socket, byte* buffer, int* length, bool peer)
    {
        if (length == null)
        {
            return ErrorEfault;
        }
        int capacity = *length;
        *length = 0;
        if (capacity < 0)
        {
            return ErrorEinval;
        }
        if (capacity > 0 && buffer == null)
        {
            return ErrorEfault;
        }
        uint address;
        ushort port;
        int result = NativeTcpSocketDescriptors.Contains(socket)
            ? NativeTcpSocketDescriptors.GetAddress(socket, peer, out address, out port)
            : NativeSocketDescriptors.GetAddress(socket, peer, out address, out port);
        if (result == ErrorEbadf)
        {
            return GetUnimplementedSocketAddress(buffer, length);
        }
        if (result != ErrorSuccess)
        {
            return result;
        }
        if (capacity < SockaddrInSize)
        {
            return ErrorEinval;
        }
        WriteIPv4Address(buffer, address, port);
        *length = SockaddrInSize;
        return ErrorSuccess;
    }

    // Both getsockname and getpeername receive a buffer capacity and return
    // an actual address length. Never leave stale lengths behind on failure.
    private static int GetUnimplementedSocketAddress(byte* socketAddress, int* socketAddressLen)
    {
        if (socketAddressLen == null)
        {
            return ErrorEfault;
        }

        int capacity = *socketAddressLen;
        *socketAddressLen = 0;
        if (capacity < 0)
        {
            return ErrorEinval;
        }

        if (capacity > 0 && socketAddress == null)
        {
            return ErrorEfault;
        }

        return ErrorEbadf;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetSocketErrorOption")]
    internal static int SystemNative_GetSocketErrorOption(nint socket, int* socketError)
    {
        if (socketError == null)
        {
            return ErrorEfault;
        }

        *socketError = 0;
        if (NativeTcpSocketDescriptors.Contains(socket))
        {
            int error = NativeTcpSocketDescriptors.GetConnectionError(socket, out int currentError);
            *socketError = currentError;
            return error;
        }
        return ErrorEbadf;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetSocketType")]
    internal static int SystemNative_GetSocketType(nint socket, int* addressFamily, int* socketType, int* protocolType, int* isListening)
    {
        if (addressFamily == null || socketType == null || protocolType == null || isListening == null)
        {
            return ErrorEfault;
        }

        *addressFamily = PalAfUnspec;
        *socketType = 0;
        *protocolType = 0;
        *isListening = 0;
        if (NativeTcpSocketDescriptors.Contains(socket))
        {
            *addressFamily = PalAfInet;
            *socketType = 1; // SocketType.Stream
            *protocolType = 6; // ProtocolType.Tcp
            return ErrorSuccess;
        }
        if (NativeSocketDescriptors.Contains(socket))
        {
            *addressFamily = PalAfInet;
            *socketType = 2; // SocketType.Dgram
            *protocolType = 17; // ProtocolType.Udp
            return ErrorSuccess;
        }
        return ErrorEbadf;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetSockOpt")]
    internal static int SystemNative_GetSockOpt(nint socket, int optionLevel, int optionName, byte* optionValue, int* optionLen)
    {
        if (optionLen == null)
        {
            return ErrorEfault;
        }

        int capacity = *optionLen;
        *optionLen = 0;
        if (capacity < 0 || optionLevel < 0 || optionName < 0)
        {
            return ErrorEinval;
        }

        if (capacity > 0 && optionValue == null)
        {
            return ErrorEfault;
        }

        return ErrorEbadf;
    }


    /// <summary>
    /// The raw socket-option PAL entry points are separate native symbols.
    /// They share the existing unimplemented-socket semantics, including
    /// capacity validation and zeroing the returned buffer length.
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetRawSockOpt")]
    internal static int SystemNative_GetRawSockOpt(nint socket, int optionLevel, int optionName, byte* optionValue, int* optionLen)
    {
        if (optionLen == null)
        {
            return ErrorEfault;
        }

        int capacity = *optionLen;
        *optionLen = 0;
        if (capacity < 0 || optionLevel < 0 || optionName < 0)
        {
            return ErrorEinval;
        }

        if (capacity > 0 && optionValue == null)
        {
            return ErrorEfault;
        }

        return ErrorEbadf;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_SetRawSockOpt")]
    internal static int SystemNative_SetRawSockOpt(nint socket, int optionLevel, int optionName, byte* optionValue, int optionLen)
    {
        if (optionLen < 0 || optionLevel < 0 || optionName < 0)
        {
            return ErrorEinval;
        }

        if (optionLen > 0 && optionValue == null)
        {
            return ErrorEfault;
        }

        return ErrorEbadf;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_SetSockOpt")]
    internal static int SystemNative_SetSockOpt(nint socket, int optionLevel, int optionName, byte* optionValue, int optionLen)
    {
        if (optionLen < 0 || optionLevel < 0 || optionName < 0)
        {
            return ErrorEinval;
        }

        if (optionLen > 0 && optionValue == null)
        {
            return ErrorEfault;
        }

        return ErrorEbadf;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetLingerOption")]
    internal static int SystemNative_GetLingerOption(nint socket, void* option)
    {
        return option == null ? ErrorEfault : ErrorEbadf;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_SetLingerOption")]
    internal static int SystemNative_SetLingerOption(nint socket, void* option)
    {
        return option == null ? ErrorEfault : ErrorEbadf;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_SetSendTimeout")]
    internal static int SystemNative_SetSendTimeout(nint socket, int millisecondsTimeout)
    {
        return millisecondsTimeout < -1 ? ErrorEinval : ErrorEbadf;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_SetReceiveTimeout")]
    internal static int SystemNative_SetReceiveTimeout(nint socket, int millisecondsTimeout)
    {
        return millisecondsTimeout < -1 ? ErrorEinval : ErrorEbadf;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetIPv4MulticastOption")]
    internal static int SystemNative_GetIPv4MulticastOption(nint socket, int multicastOption, void* option)
    {
        if (option == null)
        {
            return ErrorEfault;
        }

        return multicastOption < 0 ? ErrorEinval : ErrorEbadf;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_SetIPv4MulticastOption")]
    internal static int SystemNative_SetIPv4MulticastOption(nint socket, int multicastOption, void* option)
    {
        if (option == null)
        {
            return ErrorEfault;
        }

        return multicastOption < 0 ? ErrorEinval : ErrorEbadf;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetIPv6MulticastOption")]
    internal static int SystemNative_GetIPv6MulticastOption(nint socket, int multicastOption, void* option)
    {
        if (option == null)
        {
            return ErrorEfault;
        }

        return multicastOption < 0 ? ErrorEinval : ErrorEbadf;
    }


    [UnmanagedCallersOnly(EntryPoint = "SystemNative_SetIPv6MulticastOption")]
    internal static int SystemNative_SetIPv6MulticastOption(nint socket, int multicastOption, void* option)
    {
        if (option == null)
        {
            return ErrorEfault;
        }

        // The bundled PAL declares MULTICAST_ADD=0, DROP=1, IF=2.
        // Do not accept an unknown operation and silently claim it succeeded.
        if (multicastOption < 0 || multicastOption > 2)
        {
            return ErrorEinval;
        }

        // A managed network stack exists, but there is no native BSD socket
        // registration for this handle; do not fabricate a successful option.
        return ErrorEbadf;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_Receive")]
    internal static int SystemNative_Receive(nint socket, byte* buffer, int bufferLen, int flags, int* received)
    {
        if (received == null)
        {
            return ErrorEfault;
        }

        *received = 0;
        if (bufferLen < 0 || flags < 0)
        {
            return ErrorEinval;
        }

        if (bufferLen > 0 && buffer == null)
        {
            return ErrorEfault;
        }

        if (NativeTcpSocketDescriptors.Contains(socket))
        {
            if (flags != 0) { return ErrorEnotsup; }
            int tcpResult = NativeTcpSocketDescriptors.Receive(socket, new Span<byte>(buffer, bufferLen), out int tcpCount);
            *received = tcpCount;
            return tcpResult;
        }
        if (!NativeSocketDescriptors.Contains(socket))
        {
            return ErrorEbadf;
        }
        if (flags != 0)
        {
            return ErrorEnotsup;
        }
        int result = NativeSocketDescriptors.Receive(socket, new Span<byte>(buffer, bufferLen), out int count);
        *received = count;
        return result;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_Send")]
    internal static int SystemNative_Send(nint socket, byte* buffer, int bufferLen, int flags, int* sent)
    {
        if (sent == null)
        {
            return ErrorEfault;
        }

        *sent = 0;
        if (bufferLen < 0 || flags < 0)
        {
            return ErrorEinval;
        }

        if (bufferLen > 0 && buffer == null)
        {
            return ErrorEfault;
        }

        if (NativeTcpSocketDescriptors.Contains(socket))
        {
            if (flags != 0) { return ErrorEnotsup; }
            int tcpResult = NativeTcpSocketDescriptors.Send(socket, new ReadOnlySpan<byte>(buffer, bufferLen), out int tcpCount);
            *sent = tcpCount;
            return tcpResult;
        }
        if (!NativeSocketDescriptors.Contains(socket))
        {
            return ErrorEbadf;
        }
        if (flags != 0)
        {
            return ErrorEnotsup;
        }
        int result = NativeSocketDescriptors.Send(socket, new ReadOnlySpan<byte>(buffer, bufferLen), out int count);
        *sent = count;
        return result;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_ReceiveMessage")]
    internal static int SystemNative_ReceiveMessage(nint socket, void* messageHeader, int flags, long* received)
    {
        if (received == null)
        {
            return ErrorEfault;
        }

        *received = 0;
        if (flags < 0)
        {
            return ErrorEinval;
        }

        if (messageHeader == null)
        {
            return ErrorEfault;
        }

        return ErrorEbadf;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_SendMessage")]
    internal static int SystemNative_SendMessage(nint socket, void* messageHeader, int flags, long* sent)
    {
        if (sent == null)
        {
            return ErrorEfault;
        }

        *sent = 0;
        if (flags < 0)
        {
            return ErrorEinval;
        }

        if (messageHeader == null)
        {
            return ErrorEfault;
        }

        return ErrorEbadf;
    }

    // fcntl on a socket or a memory-mapped file's descriptor: -1, as for a bad descriptor.

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_FcntlSetIsNonBlocking")]
    internal static int SystemNative_FcntlSetIsNonBlocking(nint fd, int isNonBlocking)
    {
        if (NativeTcpSocketDescriptors.Contains(fd))
        {
            return NativeTcpSocketDescriptors.SetIsNonBlocking(fd, isNonBlocking) == ErrorSuccess ? 0 : -1;
        }
        return NativeSocketDescriptors.SetIsNonBlocking(fd, isNonBlocking) == ErrorSuccess ? 0 : -1;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_FcntlGetIsNonBlocking")]
    internal static int SystemNative_FcntlGetIsNonBlocking(nint fd, int* isNonBlocking)
    {
        if (isNonBlocking == null)
        {
            return -1;
        }
        int value;
        int result = NativeTcpSocketDescriptors.Contains(fd)
            ? NativeTcpSocketDescriptors.GetIsNonBlocking(fd, out value)
            : NativeSocketDescriptors.GetIsNonBlocking(fd, out value);
        *isNonBlocking = value;
        return result == ErrorSuccess ? 0 : -1;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_FcntlSetFD")]
    internal static int SystemNative_FcntlSetFD(nint fd, int flags)
    {
        return NativeTcpSocketDescriptors.Contains(fd)
            ? NativeTcpSocketDescriptors.SetDescriptorFlags(fd, flags)
            : NativeSocketDescriptors.SetDescriptorFlags(fd, flags);
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_FcntlGetFD")]
    internal static int SystemNative_FcntlGetFD(nint fd)
    {
        if (NativeTcpSocketDescriptors.Contains(fd))
        {
            return NativeTcpSocketDescriptors.GetDescriptorFlags(fd);
        }
        if (!NativeSocketDescriptors.Contains(fd))
        {
            return -1;
        }
        return NativeSocketDescriptors.GetDescriptorFlags(fd);
    }

    /// <summary>
    /// Release an actual native socket descriptor; leave non-socket file
    /// handles to their own backend rather than treating them as sockets.
    /// This returns libc's integer result (0 or -1), not a PAL Error enum.
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "SystemNative_Close")]
    internal static int SystemNative_Close(nint fd)
    {
        if (NativeTcpSocketDescriptors.Contains(fd))
        {
            return NativeTcpSocketDescriptors.Close(fd) == ErrorSuccess ? 0 : -1;
        }
        return NativeSocketDescriptors.Close(fd) == ErrorSuccess ? 0 : -1;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_CreateSocketEventPort")]
    internal static int SystemNative_CreateSocketEventPort(nint* port)
    {
        if (port == null)
        {
            return ErrorEfault;
        }

        *port = -1;
        return ErrorEnotsup;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_CloseSocketEventPort")]
    internal static int SystemNative_CloseSocketEventPort(nint port)
    {
        // No event ports can be created yet. Claiming that a non-null handle
        // was closed would hide a missing resource-management operation.
        return port == -1 ? ErrorEbadf : ErrorEnotsup;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_CreateSocketEventBuffer")]
    internal static int SystemNative_CreateSocketEventBuffer(int count, void** buffer)
    {
        if (buffer == null)
        {
            return ErrorEfault;
        }

        *buffer = null;
        if (count <= 0)
        {
            return ErrorEinval;
        }

        return ErrorEnotsup;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_FreeSocketEventBuffer")]
    internal static int SystemNative_FreeSocketEventBuffer(void* buffer)
    {
        // Releasing a null buffer is a no-op. No non-null event buffer was
        // allocated by this backend, so never claim that one was released.
        return buffer == null ? ErrorSuccess : ErrorEnotsup;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_TryChangeSocketEventRegistration")]
    internal static int SystemNative_TryChangeSocketEventRegistration(nint port, nint socket, int currentEvents, int newEvents, nint data)
    {
        if (port == -1 || socket == -1)
        {
            return ErrorEbadf;
        }

        if (currentEvents < 0 || newEvents < 0)
        {
            return ErrorEinval;
        }

        // Events cannot be registered: there is no native socket event port.
        return ErrorEnotsup;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_WaitForSocketEvents")]
    internal static int SystemNative_WaitForSocketEvents(nint port, void* buffer, int* count)
    {
        if (count == null)
        {
            return ErrorEfault;
        }

        *count = 0;
        if (port == -1)
        {
            return ErrorEbadf;
        }

        if (buffer == null)
        {
            return ErrorEfault;
        }

        return ErrorEnotsup;
    }

    /// <summary>
    /// Linux x64/ARM64 ancillary-data capacity. cmsghdr occupies 16 bytes,
    /// CMSG_SPACE aligns each payload to 8 bytes; in_pktinfo occupies 12
    /// bytes, and in6_pktinfo occupies 20 bytes. This is a layout query,
    /// independent of whether the kernel exposes native BSD sockets.
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetControlMessageBufferSize")]
    internal static int SystemNative_GetControlMessageBufferSize(int isIPv4, int isIPv6)
    {
        const int IPv4PacketInfoCmsgSize = 32;
        const int IPv6PacketInfoCmsgSize = 40;
        return (isIPv4 != 0 ? IPv4PacketInfoCmsgSize : 0)
             + (isIPv6 != 0 ? IPv6PacketInfoCmsgSize : 0);
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_TryGetIPPacketInformation")]
    internal static int SystemNative_TryGetIPPacketInformation(void* messageHeader, int isIPv4, void* packetInfo)
    {
        if (messageHeader == null || packetInfo == null || (isIPv4 != 0 && isIPv4 != 1))
        {
            return 0;
        }

        // Returning false tells CoreLib not to consume packetInfo. Native
        // ReceiveMessage is still unavailable; no ancillary data was filled.
        return 0;
    }

    /// <summary>
    /// Translate Linux /proc/net/tcp state values to System.Net's TcpState.
    /// The managed enum values are part of .NET's public API (Unknown=0,
    /// Closed=1, Listen=2, SynSent=3 ... TimeWait=11).
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "SystemNative_MapTcpState")]
    internal static int SystemNative_MapTcpState(int nativeState)
    {
        return nativeState switch
        {
            1 => 5,  // TCP_ESTABLISHED -> Established
            2 => 3,  // TCP_SYN_SENT -> SynSent
            3 => 4,  // TCP_SYN_RECV -> SynReceived
            4 => 6,  // TCP_FIN_WAIT1 -> FinWait1
            5 => 7,  // TCP_FIN_WAIT2 -> FinWait2
            6 => 11, // TCP_TIME_WAIT -> TimeWait
            7 => 1,  // TCP_CLOSE -> Closed
            8 => 8,  // TCP_CLOSE_WAIT -> CloseWait
            9 => 10, // TCP_LAST_ACK -> LastAck
            10 => 2, // TCP_LISTEN -> Listen
            11 => 9, // TCP_CLOSING -> Closing
            12 => 4, // TCP_NEW_SYN_RECV -> SynReceived
            _ => 0,  // Unknown
        };
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_Poll")]
    internal static int SystemNative_Poll(void* pollEvents, uint eventCount, int timeout, uint* triggered)
    {
        if (triggered == null)
        {
            return ErrorEfault;
        }

        *triggered = 0;
        if (eventCount > 0 && pollEvents == null)
        {
            return ErrorEfault;
        }

        if (timeout < -1)
        {
            return ErrorEinval;
        }

        // No native polling engine is present; a supported argument shape
        // must not be mistaken for a functioning poll implementation.
        return ErrorEnotsup;
    }

    // --------------- network interfaces: none known ---------------

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetNetworkInterfaces")]
    internal static int SystemNative_GetNetworkInterfaces(int* count, void** interfaces, int* addressCount, void** addresses)
    {
        // Success with no interface: NetworkInterface.GetAllNetworkInterfaces is empty.
        // A null output slot must not crash the kernel during enumeration.
        if (count == null || interfaces == null || addressCount == null || addresses == null)
        {
            return ErrorEfault;
        }

        *count = 0;
        *interfaces = null;
        *addressCount = 0;
        *addresses = null;
        return 0;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_CreateNetworkChangeListenerSocket")]
    internal static int SystemNative_CreateNetworkChangeListenerSocket(nint* socket)
    {
        if (socket == null)
        {
            return ErrorEfault;
        }

        *socket = -1;
        return ErrorEnotsup;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_ReadEvents")]
    internal static int SystemNative_ReadEvents(nint socket, void* onNetworkChange)
    {
        if (onNetworkChange == null)
        {
            return ErrorEfault;
        }

        // No native listener socket can be created on this backend.
        return socket == -1 ? ErrorEbadf : ErrorEnotsup;
    }

    // --------------- memory-mapped files and shared memory: none ---------------

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_MMap")]
    internal static nint SystemNative_MMap(nint address, ulong length, int protections, int flags, nint fd, long offset)
    {
        return -1; // MAP_FAILED
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_MUnmap")]
    internal static int SystemNative_MUnmap(nint address, ulong length) => -1;

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_MSync")]
    internal static int SystemNative_MSync(nint address, ulong length, int flags) => -1;

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_MAdvise")]
    internal static int SystemNative_MAdvise(nint address, ulong length, int advice) => -1;

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_ShmOpen")]
    internal static nint SystemNative_ShmOpen(byte* name, int flags, int mode) => -1;

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_ShmUnlink")]
    internal static int SystemNative_ShmUnlink(byte* name) => -1;

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_MemfdCreate")]
    internal static nint SystemNative_MemfdCreate(byte* name, int isReadonly) => -1;

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_IsMemfdSupported")]
    internal static int SystemNative_IsMemfdSupported() => 0;

    /// <summary>
    /// sysconf for the PAL's two names: SysConfName_CLK_TCK (1) and
    /// SysConfName_PAGESIZE (2); -1 for another.
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "SystemNative_SysConf")]
    internal static long SystemNative_SysConf(int name)
    {
        switch (name)
        {
            case 1:
                return 100;
            case 2:
                return 4096;
            default:
                return -1;
        }
    }

    // --------------- dynamic libraries: none (one kernel image) ---------------
    // NativeLibrary.Load then throws DllNotFoundException.

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_LoadLibrary")]
    internal static nint SystemNative_LoadLibrary(byte* filename) => 0;


    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetDefaultSearchOrderPseudoHandle")]
    internal static nint SystemNative_GetDefaultSearchOrderPseudoHandle()
    {
        // There is no dynamic shared-object loader in the current kernel.
        // A zero handle signals that no process-wide lookup handle exists.
        return 0;
    }

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetLoadLibraryError")]
    internal static nint SystemNative_GetLoadLibraryError() => 0;

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetProcAddress")]
    internal static nint SystemNative_GetProcAddress(nint handle, byte* symbol) => 0;

    [UnmanagedCallersOnly(EntryPoint = "SystemNative_FreeLibrary")]
    internal static void SystemNative_FreeLibrary(nint handle)
    {
    }

    /// <summary>
    /// uname's release for Environment.OSVersion: "0.0.0", from NativeMemory
    /// (Cosmos's heap), which CoreLib's marshaller frees it to, like upstream's
    /// strdup.
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "SystemNative_GetUnixRelease")]
    internal static byte* SystemNative_GetUnixRelease()
    {
        byte* release = (byte*)NativeMemory.Alloc(6);
        release[0] = (byte)'0';
        release[1] = (byte)'.';
        release[2] = (byte)'0';
        release[3] = (byte)'.';
        release[4] = (byte)'0';
        release[5] = 0;
        return release;
    }

    internal static ulong GetMonotonicNs()
    {
        long ticks = Stopwatch.GetTimestamp();
        long freq = Stopwatch.Frequency;
        if (freq <= 0)
        {
            return 0;
        }
        ulong t = (ulong)ticks;
        ulong f = (ulong)freq;
        // Split mul/div: ticks * 1e9 overflows in ~147 s on a 62.5 MHz ARM64 timer.
        return (t / f) * 1_000_000_000UL + ((t % f) * 1_000_000_000UL) / f;
    }
}
