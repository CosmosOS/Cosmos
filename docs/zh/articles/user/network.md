---
source_hash: f8e6392928ff2a4225f52e725d2c25a701f850fb
---
<a id="network"></a>

# 网络

本文将介绍 Cosmos Gen3 上的网络：如何启动网络协议栈，以及如何发送和接收数据包。可用的协议有 **ARP**、**IPv4**、**IPv6**、**UDP**、**TCP**、**DHCP** 和 **DNS**，另有三个基于 TCP 构建的包：一个 **Telnet** 服务器、一个 **FTP** 服务器，以及一个 **HTTP** 客户端和服务器（包括 `https://`）。

如果你来自 Gen2，主要区别如下：

| | Gen2 | Gen3 |
|---|---|---|
| TCP | 标准 `System.Net.Sockets`（通过 plug 实现） | 标准 `System.Net.Sockets`（通过 plug 实现） |
| UDP | Cosmos 专有的 `UdpClient` 类 | 标准 `System.Net.Sockets.UdpClient`（通过 plug 实现） |
| DHCP | Cosmos 客户端类 | Cosmos 客户端类（`Cosmos.Kernel.System.Network`） |
| DNS | Cosmos 客户端类 | 标准 `System.Net.Dns`（通过 plug 实现），或 Cosmos 的 `DnsClient` |
| 网卡驱动程序 | RTL8168、E1000、PCNET | 基于驱动工具包的 Intel E1000E（任何带有 PCI 主机节点的机器；x64 上 QEMU 默认的 q35 网卡），它同样会绑定 QEMU 和 VirtualBox（82540EM）以及 VMware（82545EM）的 8254x e1000；基于驱动工具包的 Realtek RTL8168 和 RTL8169（包括以 RTL8111、RTL8110 和 RTL8411 名称销售的千兆芯片）；基于驱动工具包的 virtio-net（两种架构上均支持 PCI，ARM64 上还支持 MMIO） |

这些协议都没有实现其 RFC 中的全部功能。如果你发现 bug 或任何异常，请在我们的仓库中[提交 issue](https://github.com/CosmosOS/Cosmos/issues/new/choose)。

<a id="enable-networking-in-your-kernel"></a>

## 在内核中启用网络

网络支持由一个功能开关控制。请确保内核的 `.csproj` 没有将其关闭（默认值为 `true`）：

```xml
<PropertyGroup>
  <CosmosEnableNetwork>true</CosmosEnableNetwork>
</PropertyGroup>
```

启动时，无论是哪种网卡，都会通过驱动工具包到达 `NetworkManager`；三个驱动程序都随 `Cosmos.Kernel.Drivers` 一起提供，而每个内核都包含它。**Intel E1000E** 由 `E1000EDriver` 绑定：PCI 主机驱动程序发布该功能（function），驱动程序将其初始化并发布一个名为 `e1000e` 的接口，再由管理器的消费者注册它（[编写驱动程序](drivers.md#pci-devices)）。**Realtek RTL8168 或 RTL8169** 是许多 PC 主板和笔记本电脑上的千兆控制器，由 `Rtl8168Driver` 以同样的方式绑定，接口名为 `rtl8168`；QEMU 不模拟它，因此只会在真实机器上遇到它。**virtio-net** 设备由 `VirtioNetDriver` 通过两种传输方式之一绑定：virtio PCI 传输驱动程序在该功能之下发布一个 virtio 节点，virtio MMIO 传输驱动程序在 virt 机器的插槽之下发布一个，同一个叶子驱动程序会绑定这两者，并发布一个名为 `virtio-net` 的接口（[Virtio 设备](drivers.md#virtio-devices)）。工具包驱动程序发布的第一个接口就是主接口，顺序取决于驱动阶段绑定它们的顺序。在 x64 上，`cosmos run` 不需要额外的参数：QEMU 的 q35 默认网卡就是 e1000e。在 ARM64 上，需要显式挂接一块 virtio 网卡：

```console
$ cosmos run                          # x64: default e1000e NIC, user-mode networking
$ cosmos run --nic virtio-net-pci     # x64 or arm64: virtio NIC over PCI
$ cosmos run --nic virtio-net-device  # arm64: virtio NIC over MMIO
```

virtio PCI 功能以 MSI-X 消息的形式发送中断，在 ARM64 上由 GICv3 的 ITS 进行路由（`-M virt,gic-version=3`）；`cosmos run` 启动 ARM64 时使用 QEMU 默认的 GICv2，它没有 ITS，因此在这种情况下 PCI 网卡发布时不带中断条目，`VirtioNetDriver` 以轮询方式驱动它，每 50 ms 清空一次接收队列。因此，`--nic virtio-net-pci` 在默认的 ARM64 启动方式下同样可用，而 MMIO 网卡则在自己的 GIC 中断线上运行，是那里的中断驱动之选。

使用 QEMU 的*用户模式网络*（默认方式）时，你的内核处在一个私有的 `10.0.2.0/24` 网络中：主机可通过 **10.0.2.2** 访问，QEMU 内置的 DHCP 服务器负责分配地址，出站的 UDP/TCP 流量经 NAT 转换后发往真实网络。

下面的代码片段依赖以下 `using` 指令：

```csharp
using System.Net;
using System.Net.Sockets;
using System.Text;
using Cosmos.Kernel.System.Network;
using Cosmos.Kernel.System.Timers;
```

<a id="the-network-device"></a>

## 网络设备

`NetworkManager` 管理检测到的网卡。在进行任何配置之前，先检查是否存在设备并且已就绪：

```csharp
if (NetworkManager.DeviceCount > 0)
{
    Console.WriteLine("Device:  " + NetworkManager.Name);
    Console.WriteLine("MAC:     " + NetworkManager.MacAddress?.ToString());
    Console.WriteLine("Link up: " + NetworkManager.LinkUp);
    Console.WriteLine("Ready:   " + NetworkManager.Ready);
}
```

这些属性反映的是主适配器，也就是在没有指定其他适配器时受支持层所使用的那一个。有多块网卡时，可以枚举它们并另选一块作为主适配器：

```csharp
for (int i = 0; i < NetworkManager.DeviceCount; i++)
{
    NetworkAdapter adapter = NetworkManager.GetAdapter(i);
    Console.WriteLine($"[{i}] {adapter.Name}  {adapter.MacAddress}  link={adapter.LinkUp}");
}

NetworkAdapter second = NetworkManager.GetAdapter(1);
if (second.IsValid)
{
    NetworkManager.Primary = second;
}
```

`NetworkAdapter` 是一个句柄，而不是设备本身：它携带的是注册索引，因此默认构造的句柄不指向任何设备，其 `IsValid` 为 false。对于没有设备占用的索引，`GetAdapter` 返回的就是这样的句柄，这正是上面的赋值要加以保护的原因：`Primary` 的 setter 遇到不指向任何设备的句柄会抛出 `ArgumentException`，而 QEMU 默认只给内核一块网卡，所以在那里 `GetAdapter(1)` 不指向任何设备。

<!-- screenshot: 控制台显示 "Device: e1000e"、MAC 地址、"Link up: True"、"Ready: True" -->
![网络设备](images/network-device.png)

<a id="configure-ipv4"></a>

## 配置 IPv4

与任何操作系统一样，内核需要先有 IPv4 配置（地址、子网掩码、网关）才能与网络通信。该配置可以通过 DHCP 动态获取，也可以手动设置。

协议栈没有单独的初始化步骤。配置地址这一操作本身就会启动协议栈：它将地址和 MAC 地址映射到设备上。`NetworkStack.RemoveAllConfigIP()` 可以撤销这一操作。

<a id="dynamically-through-dhcp"></a>

### 通过 DHCP 动态配置

`DhcpClient.SendDiscoverPacket()` 会完成整个 DISCOVER → OFFER → REQUEST → ACK 交换过程，并应用得到的配置。它返回所用的毫秒数，超时则返回 `-1`：

```csharp
DhcpClient dhcpClient = new();

if (dhcpClient.SendDiscoverPacket() != -1)
{
    IPConfig? config = NetworkManager.Primary.IPConfig;
    if (config is not null)
    {
        Console.WriteLine("IP address: " + config.Address.ToString());
        Console.WriteLine("Subnet:     " + config.SubnetMask.ToString());
        Console.WriteLine("Gateway:    " + config.DefaultGateway.ToString());
    }
}
else
{
    Console.WriteLine("DHCP timed out");
}
```

<!-- screenshot: 控制台显示 DHCP 分配的 10.0.2.15 地址、子网掩码和 10.0.2.2 网关 -->
![DHCP](images/network-dhcp.png)

<a id="manually"></a>

### 手动配置

```csharp
if (!IPConfig.Enable(
        new Address4(192, 168, 1, 69),     // local address
        new Address4(255, 255, 255, 0),    // subnet mask
        new Address4(192, 168, 1, 254)))   // gateway
{
    Console.WriteLine("No adapter to configure");
}
```

这样配置的是主适配器。要配置某个特定的适配器，请传入它的句柄。当句柄不指向任何设备时，`Enable` 返回 `false`，超出最后一个适配器的索引得到的正是这种句柄：

```csharp
NetworkAdapter second = NetworkManager.GetAdapter(1);

if (second.IsValid
    && IPConfig.Enable(second,
        new Address4(192, 168, 2, 69),
        new Address4(255, 255, 255, 0),
        new Address4(192, 168, 2, 254)))
{
    Console.WriteLine("Configured the second adapter");
}
```

DHCP 一次只配置一个适配器。`new DhcpClient()` 在主适配器上进行交换，`new DhcpClient(adapter)` 则在句柄所指的适配器上进行；无论哪种方式，其他适配器都会保留各自的配置。你可以预先为每个适配器创建一个客户端，然后依次进行各自的交换：如果另一个线程中还有交换正在进行，`SendDiscoverPacket()` 会抛出 `SocketException`。`SendReleasePacket()` 将该适配器的地址交还给服务器，并使其处于未配置状态：

```csharp
NetworkAdapter second = NetworkManager.GetAdapter(1);

if (second.IsValid && new DhcpClient(second).SendDiscoverPacket() != -1)
{
    Console.WriteLine("Second adapter: " + second.IPConfig?.Address.ToString());
}
```

<a id="read-the-configuration-back"></a>

### 读取配置

每个适配器都带有当前在其上生效的配置，未配置时则为 `null`：

```csharp
Console.WriteLine(NetworkManager.Primary.IPConfig?.Address.ToString());
Console.WriteLine(NetworkManager.GetAdapter(1).IPConfig?.SubnetMask.ToString());
```

## IPv6

IPv4 配置还会在设备上启用一个 IPv6 链路本地地址：`fe80::/64`，接口标识符由其 MAC 地址派生（RFC 4291 附录 A）。在 QEMU 的默认网卡上，该地址为 `fe80::5054:ff:fe12:3456`。邻居发现（Neighbor Discovery）解析链路上的地址，方式与 IPv4 下的 ARP 相同，ICMPv6 回显在两个方向上都能工作。

```csharp
Address6? linkLocal = NetworkManager.Primary.LinkLocalAddress;   // null until the device is configured

Icmpv6Client ping = new();
ping.Connect(new Address6(0xFEC0_0000, 0, 0, 2));               // QEMU user networking answers on fec0::2
ping.SendEcho();

Cosmos.Kernel.System.Network.EndPoint from = new(Address6.Zero, 0);
int elapsedMs = ping.Receive(ref from, 5000);                  // -1 on timeout
ping.Close();
```

| | IPv4 | IPv6 |
|---|---|---|
| 地址 | `IPConfig.Enable` 或 DHCP | 链路本地地址，由 MAC 地址派生 |
| 地址解析 | ARP | 邻居发现（请求与通告） |
| Ping | `IcmpClient` | `Icmpv6Client` |
| UDP 和 TCP | `UdpPacket`、`TcpPacket` | 同样这两个类，校验和基于 IPv6 伪首部计算 |
| DNS | `DnsClient`，A 记录 | 同一个客户端，AAAA 记录 |

IPv6 目前尚未涵盖的内容：链路本地以外的地址（路由器通告会被忽略，没有 SLAAC 也没有 DHCPv6，因此只能访问链路上的目标），以及 .NET 套接字类上的 `AddressFamily.InterNetworkV6`。

## UDP

UDP 通过标准的 .NET `System.Net.Sockets.UdpClient` 实现，不需要任何 Cosmos 专有的类。`Cosmos.Kernel.System.Network` 有一个自己的 `UdpClient`（数据包级客户端），因此像上面那样同时导入两个命名空间时，请写出 .NET 那个类的完整名称。发送会立即发出；接收时则要轮询 `Available`（在没有待处理数据时接收会阻塞）：

```csharp
var udpClient = new System.Net.Sockets.UdpClient(4242);

/* Send data: 10.0.2.2 is the host under QEMU user networking */
byte[] message = Encoding.ASCII.GetBytes("Hello from CosmosOS!");
udpClient.Send(message, message.Length, new IPEndPoint(IPAddress.Parse("10.0.2.2"), 4242));

/* Receive data */
IPEndPoint remote = new(IPAddress.Any, 0);
while (udpClient.Available == 0)
{
    TimerManager.Wait(100);
}

byte[] data = udpClient.Receive(ref remote);
Console.WriteLine("Received '" + Encoding.ASCII.GetString(data) + "' from " + remote.Address);

udpClient.Close();
```

<!-- screenshot: 控制台显示从主机回传的 UDP 回显 -->
![UDP](images/network-udp.png)

构造函数、`Connect` 和 `Send` 也接受主机名，例如 `udpClient.Send(message, message.Length, "example.com", 4242)`。数据报会发往该名称解析出的第一个地址。

一个端口同一时间只属于一个客户端。在已被占用的端口上创建第二个客户端会抛出 `SocketException`（`SocketError.AddressAlreadyInUse`），与 PC 上的 .NET 一致。在调用 `Close` 之前，端口会一直被占用，因此请关闭每个不再使用的客户端。

端口传入 0（如 `new UdpClient(0)`）时，会得到任意一个空闲端口，可以从 `((IPEndPoint)udpClient.Client.LocalEndPoint!).Port` 读取是哪一个。用 `new UdpClient()` 创建、没有指定端口的客户端，会在第一次发送或连接时占用一个空闲端口。

如果两个客户端各自绑定到不同的地址（`new UdpClient(new IPEndPoint(address, port))`），它们就可以共用一个端口，各自接收发往自己地址的数据。

<a id="tcp-client"></a>

## TCP 客户端

TCP 同样通过标准的 .NET 类实现：`TcpClient`、`TcpListener` 和 `NetworkStream`。

```csharp
var tcpClient = new TcpClient();
tcpClient.Connect(IPAddress.Parse("10.0.2.2"), 4343);

NetworkStream stream = tcpClient.GetStream();

/* Send data */
byte[] message = Encoding.ASCII.GetBytes("Hello from CosmosOS!");
stream.Write(message, 0, message.Length);

/* Receive data */
while (!stream.DataAvailable)
{
    TimerManager.Wait(100);
}

byte[] buffer = new byte[tcpClient.ReceiveBufferSize];
int bytesRead = stream.Read(buffer, 0, buffer.Length);
Console.WriteLine("Received '" + Encoding.ASCII.GetString(buffer, 0, bytesRead) + "'");

tcpClient.Close();
```

`Read` 与在 .NET 中一样会等待数据：字节一到达它就返回，只有在对端关闭连接后才返回 0，因此 `DataAvailable` 循环是可选的。设置 `ReadTimeout`（即套接字的 `ReceiveTimeout`）可以限定等待时间，超时后 `Read` 会抛出 `IOException`。

服务器发来的字节会在连接的接收缓冲区中等待，直到 `Read` 将其取走。该缓冲区容量为 32 KiB，即 `ReceiveBufferSize` 返回的大小，连接会告诉服务器其中还剩多少空间，因此无论服务器发送得多快，一个连接中未读的字节都不会超过 32 KiB。缓冲区满时，服务器会等待；一旦 `Read` 腾出一个完整报文段的空间（约 1.4 KiB），服务器就会继续发送。等待期间不会丢失任何数据。

`Write` 在字节进入连接的发送缓冲区后就返回，而不是等服务器收到之后。该缓冲区容量为 32 KiB：服务器表示能接收多快，连接就以多快的速度从中发送，并重传网络丢失的任何数据。缓冲区满时，`Write` 会等待服务器腾出空间。停止读取的服务器可以让缓冲区一直保持满的状态，而连接不会因此失败，所以请设置 `WriteTimeout`（即套接字的 `SendTimeout`）来限定整个调用的时长，超时后 `Write` 会抛出 `IOException`。已经排入队列的字节仍会发出。`Close` 同样会保留缓冲区中尚未发出的内容：这些字节会在连接结束前发出，`Close` 最多等待 5 秒让服务器确认收到，之后把剩下的交给协议栈处理。

服务器拒绝连接（`SocketError.ConnectionRefused`）或 5 秒内没有应答（`SocketError.TimedOut`）时，`Connect` 会抛出 `SocketException`。服务器发送应答后立即关闭（例如 HTTP 服务器响应 `Connection: close` 时）的情况，读取方式相同：`Read` 先返回服务器发送的内容，然后返回 0。之后请关闭客户端，因为只有你这一端也关闭后，连接才会结束。

`Connect` 和构造函数也接受主机名，例如 `new TcpClient("example.com", 80)`。名称的解析方式与 `Dns.GetHostAddresses` 相同（见下文的 [DNS](#dns)），因此内核需要一个域名服务器。一个名称可以有多个地址：内核会依次尝试，直到有一个连接成功；如果全部失败，你会收到最后一个地址的异常。名称不存在时，同样会抛出 `SocketException`（`SocketError.HostNotFound`）。

默认情况下，连接从一个空闲端口发出。如果服务器或防火墙只接受某个特定的端口，可以把它传给构造函数，例如 `new TcpClient(new IPEndPoint(IPAddress.Any, 5000))`，然后调用 `Connect`。该端口被监听器占用时，构造函数会抛出 `SocketException`（`SocketError.AddressAlreadyInUse`）。

多个客户端可以从同一个端口连接，只要每个客户端连接的是不同的服务器，或同一服务器的不同端口。其中一个保持连接期间，再次用 `Connect` 连接同一目标会抛出 `SocketException`（`SocketError.AddressNotAvailable`）。`Connect` 失败后，该客户端下一次尝试会从空闲端口发出，与 .NET 的行为一致。要从你指定的端口重试，请创建新的客户端。

连接建立后，如果服务器重置连接，或者在局域网上约 100 秒内不再确认你写入的字节（链路较慢时更久），连接就会失败。此后 `Write` 会抛出 `IOException`，而 `Read` 会先返回已经到达的数据，然后同样抛出异常。没有数据要发送的连接察觉不到服务器已经消失，因此请设置 `ReadTimeout` 来限定等待它的 `Read`。像上面那样的 `DataAvailable` 循环在失败的连接上永远不会结束，因为不会再有数据到达：请调用 `Read` 来得知失败。

<!-- screenshot: 控制台显示从主机回传的 TCP 回显 -->
![TCP 客户端](images/network-tcp-client.png)

<a id="tcp-server"></a>

## TCP 服务器

`TcpListener` 接受传入的连接。轮询 `Pending()` 可以避免在 `AcceptTcpClient()` 中阻塞：

```csharp
var listener = new TcpListener(IPAddress.Any, 4444);
listener.Start();
Console.WriteLine("Listening on port 4444...");

while (!listener.Pending())
{
    TimerManager.Wait(100);
}

TcpClient client = listener.AcceptTcpClient();
Console.WriteLine("Client connected!");

NetworkStream stream = client.GetStream();
while (!stream.DataAvailable)
{
    TimerManager.Wait(100);
}

byte[] buffer = new byte[client.ReceiveBufferSize];
int bytesRead = stream.Read(buffer, 0, buffer.Length);
Console.WriteLine("Received '" + Encoding.ASCII.GetString(buffer, 0, bytesRead) + "'");

/* Echo it back */
stream.Write(buffer, 0, bytesRead);

client.Close();
listener.Stop();
```

有些客户端在发送请求后会关闭自己的发送方向，然后等待应答。读取完请求后 `Read` 返回 0，而 `Write` 仍然可以发送应答：调用 `Close` 时连接才会结束。已接受的客户端的流在等待和失败方面与客户端的流相同（[TCP 客户端](#tcp-client)），只是两端的角色互换。

一个监听端口可以同时应答多个客户端。每个客户端的握手都会打开一个独立的连接，按客户端到达的顺序等待 `AcceptTcpClient` 将其返回，在此之前保留其客户端发送的数据。`Start(backlog)` 设置端口最多保留多少个连接（包括正在握手的连接），上限为 64（`Start()` 请求的就是上限）。如果客户端到达时端口已保留了这么多连接，它不会得到应答，其协议栈会在一秒或更久之后重试。如果客户端连接的端口上没有监听器，连接会立即被拒绝。`Stop` 会重置无人接受的连接，而在另一个线程中阻塞的 `AcceptTcpClient` 会抛出 `SocketException`。

两个监听器不能占用同一个端口，除非各自绑定到不同的地址。其中一个正在监听时，对另一个调用 `Start` 会抛出 `SocketException`（`SocketError.AddressAlreadyInUse`）。前一个停止之后，新的监听器可以立即在该端口上启动，即使前一个监听器的客户端仍处于连接状态。已停止的监听器也可以再次启动：对同一个对象调用 `Start`，它就会在同一个端口上监听。

端口为 0 时，`Start` 会选择一个空闲端口。监听器启动后，可以从 `((IPEndPoint)listener.LocalEndpoint).Port` 读取是哪一个。调用 `Stop` 之后，下一次 `Start` 会重新选择一个空闲端口，可能与之前的不同。

要从主机访问 QEMU 用户模式网络中的监听器，请用 `cosmos run --hostfwd tcp::4444-:4444` 将主机端口转发到客户机（可重复使用；直接使用 QEMU 时写作 `-nic user,model=e1000e,hostfwd=tcp::4444-:4444`），然后在主机上连接 `localhost:4444`。这个连接由 QEMU 自己接受，因此当客户机的端口上还没有监听器时，客户端会先连接成功，随后连接立即被关闭。

如果需要通过网络使用交互式 shell，[Cosmos.Network.Telnet](https://github.com/CosmosOS/Cosmos.Network.Telnet) 包中的 `TelnetServer` 会为每个客户端提供一个独立的控制台会话（[控制台会话与 Telnet](sessions.md)）。

<!-- screenshot: 控制台显示 "Listening on port 4444..."、"Client connected!" 和收到的消息 -->
![TCP 服务器](images/network-tcp-server.png)

<a id="ftp-server"></a>

## FTP 服务器

[Cosmos.Network.Ftp](https://github.com/CosmosOS/Cosmos.Network.Ftp) 包通过 FTP 提供 VFS 中的一个目录。版本 2 是 Gen3 的版本；1.x 用于 Gen2。在内核中添加 `<PackageReference Include="Cosmos.Network.Ftp" Version="2.0.0" />`，并在网络配置完成且文件系统挂载之后启动服务器：

```csharp
using System.Threading;
using Cosmos.Network.Ftp;

FtpServer server = new("/mnt");
new Thread(server.Listen).Start(); // Listen() serves every client until server.Close()
```

客户端会把 `/mnt` 视为 `/`，并且无法离开它。不设置 `Authenticate` 时，任何用户名配任何密码都能登录；设置它即可校验凭据。传输采用被动模式，默认使用 50000 到 50009 端口（`PassivePortMin` 和 `PassivePortMax`），因此在 QEMU 用户模式网络下，除了控制端口之外还要转发这些端口：`cosmos run --hostfwd tcp::2121-:21 --hostfwd tcp::50000-:50000 ...`，然后执行 `curl ftp://localhost:2121/`。`PASV` 应答中给出的是客户机自己的地址 10.0.2.15，主机无法访问该地址：curl 会忽略它，但 FileZilla 会连接它，因此请设置 `PassiveAddress = IPAddress.Loopback`，让 `PASV` 改为给出 127.0.0.1。

<a id="http-and-https"></a>

## HTTP 和 HTTPS

HTTP 是 Web 和大多数在线 API 所使用的协议，如今几乎所有 HTTP 流量都以 `https://` 的形式加密传输。[Cosmos.Network.Http](https://github.com/CosmosOS/Cosmos.Network.Http) 包为你的内核提供了同时支持 HTTP 和 HTTPS 的 HTTP/1.1 客户端和服务器。它是移植到 Gen3 的 [.NET nanoFramework 的 System.Net.Http](https://github.com/nanoframework/System.Net.Http)，因此它的 `HttpClient` 在 `Get`、`GetString` 等调用内部等待响应，这些调用在 nanoFramework 中对应桌面版的 `GetAsync` 和 `GetStringAsync`。

添加该包时还要加上第二行，把 `System.Net.Http` 从隐式 using 中移除，因为 Cosmos SDK 会开启 `ImplicitUsings`，而该命名空间带来的 .NET `HttpClient` 会让对该包 `HttpClient` 的每一次使用都成为有歧义的引用（CS0104）：

```xml
<ItemGroup>
  <PackageReference Include="Cosmos.Network.Http" Version="3.0.0" />
  <Using Remove="System.Net.Http" />
</ItemGroup>
```

该包还声明了自己的 `HttpListener`、`HttpStatusCode` 以及其他在 `System.Net` 中也存在的类型，因此出于同样的原因，使用该包的文件不导入 `System.Net`，尽管本页开头列出的 `using` 指令中有它。

<a id="fetch-a-page"></a>

### 获取网页

使用主机名需要域名服务器，当 DHCP 服务器的确认消息中给出了域名服务器时，DHCP 会注册它；如果是手动配置，请按下面 [DNS](#dns) 一节所示添加一个。网络配置完成后，客户端只需一次调用就能获取网页：

```csharp
using Cosmos.Network.Http;

using HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

using HttpResponseMessage response = client.Get("https://example.com/");
Console.WriteLine("GET https://example.com/: " + (int)response.StatusCode + " " + response.ReasonPhrase);
Console.WriteLine("Content-Type: " + response.Content.Headers.ContentType);

string html = response.Content.ReadAsString();
int start = html.IndexOf("<title>") + "<title>".Length;
Console.WriteLine("Title: " + html.Substring(start, html.IndexOf("</title>") - start));
```

<!-- screenshot: 控制台显示 "GET https://example.com/: 200 OK"、"Content-Type: text/html; charset=utf-8" 和 "Title: Example Domain" -->
![HTTPS 客户端](images/network-http.png)

无论状态如何，`Get` 都会返回响应，`Post`、`Put`、`Patch`、`Delete` 和 `Send` 也是如此，重定向也不例外：客户端不跟随任何重定向，因此 3xx 会作为响应返回，其 `Location` 位于响应头中。`GetString` 和 `GetByteArray` 只返回响应体，无从报告状态，因此遇到 404 这类错误状态时会抛出 `HttpRequestException`。请释放每个响应（就像 `using` 声明所做的那样），这样它的连接才会被关闭，或者回到连接池供下一个请求使用。

其他所有失败也都表现为 `HttpRequestException`，无论请求是由哪个调用发出的：连接被拒绝、名称无法解析、证书被拒绝，或者响应被截断。它最内层的异常会说明原因。

**请设置 `Timeout`。** 它默认是无限的，与 nanoFramework 上一样，因此停止应答的服务器会占住调用线程，每次读取套接字最长都可能等上五分钟。`Timeout` 缩短每一次读取的等待时间，无论读取的是响应头部还是响应体，因此服务器一旦沉默，在这么长时间内收不到数据，调用就会以 `HttpRequestException` 失败。持续发送数据的服务器则不会被切断，无论它发送得多慢。

对于 `https://` 地址，TLS 在包内部运行，由 BouncyCastle 的托管代码实现，因为 BCL 的 `SslStream` 会调用 OpenSSL，而内核中没有 OpenSSL。只有当服务器的证书链通向 Mozilla 的某个根证书（这些根证书内嵌在包中），并且其证书写明的主机名正是客户端所请求的那个时，客户端才会继续。第一次握手比之后的握手耗时更长，因为它要先解析这些根证书。

客户端的三个属性会改变它提供的协议版本以及它信任的对象。`SslProtocols` 默认只有 TLS 1.2，与 nanoFramework 上一样，设为 `SslProtocols.None` 则还会提供 TLS 1.3；该属性使用的是 .NET 自己的 `SslProtocols` 枚举，因此文件需要 `using System.Security.Authentication;`。`HttpsAuthentCert` 接受你自己的证书颁发机构的证书，类型是该包的 `X509Certificate`（PEM 或 DER），此后该客户端信任由这个机构签发的服务器，而不再信任 Mozilla 的根证书。`SslVerification = SslVerification.NoVerification` 会完全跳过检查，这会让内核与服务器之间的任何人都能冒充服务器并读取流量，因此只应在测试中使用。

无论如何设置，内核都要为这一交换过程提供两样东西。会话密钥来自 BouncyCastle 的生成器，它从 `RandomNumberGenerator` 获取种子，而后者在 Cosmos 中就是内核 CSPRNG（[随机数](random.md)）。证书的日期与 `DateTime.UtcNow` 进行比较，因此内核的时钟必须准确。在 QEMU 下它是准确的，因为 QEMU 的 RTC 保存的是 UTC 时间。

<a id="serve-requests"></a>

### 处理请求

`HttpListener` 是服务器端。`GetContext` 接受连接并交回下一个请求，在请求到达或监听器停止之前它不会返回，因此循环运行在自己的线程上，而不是在 `Run()` 中，否则只要没有请求到来，它就会一直占住 `Run()`：

```csharp
using System.Text;
using System.Threading;
using Cosmos.Network.Http;

HttpListener listener = new HttpListener("http", 8080);
listener.Start();

new Thread(() =>
{
    while (listener.IsListening)
    {
        HttpListenerContext context = listener.GetContext();
        if (context == null)
        {
            break; // Stop() or Close() was called from another thread
        }

        byte[] body = Encoding.UTF8.GetBytes("Hello from Cosmos! You asked for " + context.Request.RawUrl + "\n");
        HttpListenerResponse response = context.Response;
        response.ContentType = "text/plain";
        response.ContentLength64 = body.Length;
        response.OutputStream.Write(body, 0, body.Length);
        response.Close();
    }
}).Start();
```

调用 `GetContext` 的线程服务所有连接（包括 TLS 握手），而不会因等待某一个客户端而停住。请在同一个线程上处理它返回的每个请求，因为监听器的套接字只归为它服务的那个线程使用：关闭响应会把一个保持打开（keep-alive）的连接交还给 `GetContext` 所监视的列表。

`Stop()` 可以从另一个线程调用。此时，正在等待请求的 `GetContext` 会在 50 ms 内返回 `null`，而正在处理请求的线程在作出应答后会发现 `IsListening` 为 false，因此无论哪种情况，循环都会结束。

要在 QEMU 用户模式网络下访问该服务器，请转发它的端口，然后从主机上发起请求：

```console
$ cosmos run --hostfwd tcp::8080-:8080    # in one terminal
$ curl http://localhost:8080/hello        # in another
Hello from Cosmos! You asked for /hello
```

用 `"https"` 前缀创建的监听器，在 `HttpsCert` 持有证书及其私钥（PEM 或 DER）后即可提供 `https://` 服务，默认提供 TLS 1.3 和 1.2。当证书和私钥分别是两个 PEM 文本字符串时，可以像下面这样创建监听器，然后像上面一样启动它，并用同一个循环处理请求：

```csharp
HttpListener listener = new HttpListener("https", 443)
{
    HttpsCert = new X509Certificate2(certificatePem, privateKeyPem, null),
};
```

这里的 `X509Certificate2` 是该包的类，而不是 `System.Security.Cryptography.X509Certificates` 中的那个，因为 .NET 的那个同样通过 OpenSSL 解析证书。它的构造函数以私钥作为第二个参数，以私钥的密码作为第三个参数，私钥未加密时传 `null`。以同样的方式转发端口（`--hostfwd tcp::8443-:443`）后，当 `cert.pem` 是一个写明 `localhost` 的证书时，监听器会应答 `curl --cacert cert.pem https://localhost:8443/`。

## DNS

有两个 API 可以解析名称：标准的 `System.Net.Dns`，以及 Cosmos 的 `DnsClient`。无论使用哪一个，都要注册一个域名服务器，因为没有可供读取的 `resolv.conf`，而域名服务器通常由 DHCP 提供：

```csharp
DnsConfig.Add(new Address4(1, 1, 1, 1));   // Cloudflare public DNS

IPAddress[] addresses = Dns.GetHostAddresses("github.com");
Console.WriteLine("github.com resolved to " + addresses[0].ToString());
```

`System.Net.Dns` 通过平台层上的一个 plug 到达 Cosmos 的解析器，它的所有入口点最终都汇集到这个 plug，因此所有阻塞重载都靠这一个 plug 就能工作。与桌面运行时相比有两处细节不同：查找失败时会抛出 `SocketException`，而 Cosmos 客户端则返回 null；`Dns.GetHostName()` 返回的是 `DnsConfig.HostName`，而这个值不会有任何代码替你设置。

Cosmos 的 `DnsClient` 是另一条途径，当你需要应答数据包或完整的应答列表时，就应该使用它：

```csharp
DnsConfig.Add(new Address4(1, 1, 1, 1));   // Cloudflare public DNS

var dnsClient = new DnsClient();
dnsClient.Connect(new Address4(1, 1, 1, 1));

/* Query a single domain name */
dnsClient.SendQuery("github.com");

/* Receive the answer (5 s timeout) */
Address? address = dnsClient.Receive(5000);
if (address != null)
{
    Console.WriteLine("github.com resolved to " + address.ToString());
}

dnsClient.Close();
```

多个查找可以同时进行，无论是来自多个线程，还是使用多个 `DnsClient` 实例：每个客户端都从自己专用的 UDP 端口发出查询。一个客户端一次只跟踪一个查找：再次调用 `SendQuery` 之后，它只读取这次查询的应答。

DNS 在两个 IP 版本上是同一个协议，因此 `DnsClient` 同时支持两者。有两件事相互独立地变化：传给 `Connect` 的服务器地址决定由哪个版本承载查询，传给 `SendQuery` 的记录类型决定应答中包含哪个地址族。IPv4 查询可以请求 IPv6 地址，反之亦然：

```csharp
using Cosmos.Kernel.System.Network.Protocols.Dns;   // DnsRecordType, part of the packet seam (COSMOS0002)

/* Ask for the IPv6 address, over whichever version reaches the server */
dnsClient.SendQuery("github.com", DnsRecordType.AAAA);

/* Every address record for the name, after any CNAME chain */
List<Address>? all = dnsClient.ReceiveAll(5000);
```

DHCP 则是相反的情况，仍然只支持 IPv4：DHCPv6 是另一个协议，而不是在 IPv6 上运行的 DHCP，它与 DHCP 的端口、消息类型和选项代码都不相同。

<!-- screenshot: 控制台显示 github.com 被解析为一个 IP 地址 -->
![DNS](images/network-dns.png)

<a id="crafting-packets"></a>

## 构造数据包

客户端背后的数据包类型作为实验性扩展点公开：内核可以自己构建协议数据包，通过协议栈发送，并接收解析后的数据包对象而不是负载字节。该扩展点带有 `COSMOS0002` 诊断（[公共 API 跟踪](../dev/public-api.md)）；在内核项目明确承认缺少兼容性承诺之前，引用它会导致构建错误：

```xml
<PropertyGroup>
  <NoWarn>$(NoWarn);COSMOS0002</NoWarn>
</PropertyGroup>
```

该扩展点由三部分组成：

| 部分 | 成员 |
|------|---------|
| 数据包类型 | `EthernetPacket`、`ArpRequestEthernet`/`ArpReplyEthernet`、`InternetPacket`、`IPPacket`、`IcmpEchoRequest`/`IcmpEchoReply`、`UdpPacket`、`DhcpDiscover`/`DhcpRequest`/`DhcpRelease`、`DnsPacketQuery`/`DnsPacketAnswer`、`TcpPacket` |
| 发送与注入 | `NetworkStack.Send(InternetPacket)` 将构建好的数据包加入队列并解析其邻居地址；`NetworkStack.HandlePacket` 将原始帧注入接收路径 |
| 数据包级客户端 I/O | `UdpClient.Send(UdpPacket)` / `UdpClient.ReceivePacket(timeout)`、`IcmpClient.Send(IcmpPacket)` / `IcmpClient.ReceivePacket(timeout)` |

数据包类型构成 `Cosmos.Kernel.System.Network.Protocols` 子树：`EthernetPacket` 和 `InternetPacket` 位于其根部，然后每个协议一个命名空间（`Arp`、`Dns`、`IPv4` 及其下的 `IPv4.Dhcp`、`Tcp`、`Udp`）。发送、注入和客户端成员仍保留在 `Cosmos.Kernel.System.Network` 中各自的稳定类型上。

该扩展点用于构建和读取协议栈已经支持的数据包类型，而不是用于添加新类型：它们的线路格式字段、首部校验和辅助方法以及 `InitializeFields` 解析钩子都是协议栈内部的，因此内核只能构造数据包并读取其属性，而不能派生出自己的类型。

`UdpPacket` 和 `TcpPacket` 用同一个类支持两个 IP 版本。它们并不派生自 `IPPacket`；它们把承载自己的数据包保存在 `Network` 属性中，该属性的类型是与版本无关的 `InternetPacket`。构建时传入两个相同版本的地址，然后把 `packet.Network` 交给 `NetworkStack.Send`：

```csharp
using Cosmos.Kernel.System.Network.Protocols.Udp;

UdpPacket datagram = new UdpPacket(localIp, remoteIp, 5000, 4242, payload);
NetworkStack.Send(datagram.Network);
```

如果两个地址的版本不一致，会抛出 `ArgumentException`，而不是截断其中一个。

下面是一个手工构造的回显请求，通过调用者选择的标识符和序列号与其应答相对应：

```csharp
using Cosmos.Kernel.System.Network;
using Cosmos.Kernel.System.Network.Protocols.IPv4;

IPConfig? config = NetworkManager.Primary.IPConfig;
if (config is null)
{
    Console.WriteLine("The primary adapter has no IPv4 configuration.");
    return;
}

Address localIp = config.Address;
Address gateway = config.DefaultGateway;

IcmpClient icmp = new IcmpClient();
icmp.Connect(gateway);

IcmpEchoRequest request = new IcmpEchoRequest(localIp, gateway, id: 0x1234, sequence: 7);

if (!NetworkStack.Send(request))
{
    Console.WriteLine("No interface carries " + localIp.ToString());
    return;
}

if (icmp.ReceivePacket(5000) is IcmpEchoReply reply
    && reply.IcmpId == 0x1234 && reply.IcmpSequence == 7)
{
    Console.WriteLine("reply from " + reply.SourceIP.ToString());
}

icmp.Close();
```

数据包类型实际遵循的约定：

- 构建型构造函数在构造时写入完整的帧，包括长度和校验和；之后不会重新计算任何内容，因此构造完成后不得修改首部字节。
- 首部属性是构造时从 `RawData` 解析出的快照；写入 `RawData` 不会刷新它们。
- 解析型构造函数（`new XxxPacket(byte[])`）直接引用调用者的数组，不进行复制。
- `NetworkStack.Send` 根据数据包的源 IP 确定发送设备，没有已配置的接口与之匹配时返回 `false`；除非目标是广播或多播组，否则目标 MAC 地址在 IPv4 上通过 ARP 解析，在 IPv6 上通过邻居发现解析。
- UDP 校验和因版本而异，而且它是唯一因版本而异的字段。接收负载的构建型构造函数会写入校验和；只接收长度的构造函数则将该字段留为零，这在 IPv4 上表示“未计算”，在 IPv6 上则是非法的，因此负载就位后请调用 `WriteChecksum()`。
- 只由 IPv4 承载的协议是 `IPPacket` 的子类：将协议号和负载长度传给构建型构造函数，并在 `DataOffset` 处写入负载。两个版本都承载的协议则改为组合一个 `InternetPacket`，就像 `UdpPacket` 和 `TcpPacket` 那样。

<a id="current-limitations"></a>

## 当前限制

- `System.Net.Dns` 只解析 A 记录。.NET 套接字类只能连接到 IPv4 地址，AAAA 应答指向的主机它们无法访问，因此 `AddressFamily.InterNetworkV6` 会被直接拒绝。Cosmos 的 `DnsClient` 没有这一限制，对于 AAAA 记录会返回 `Address6`。
- 不支持反向查找。`Dns.GetHostEntry(IPAddress)` 需要针对 `in-addr.arpa` 发出 PTR 查询，而解析器不会发送这种查询，因此它会抛出异常，而不是返回名称。
- `Dns` 的异步重载未经验证。`GetHostAddressesAsync` 以及 `Begin`/`End` 方法对都会到达同一个 plug，但它们是通过把阻塞调用排入线程池来到达的，而这个内核尚未针对线程池进行过测试。阻塞重载才是经过测试的路径。
- IPv6 止步于链路。有链路本地地址、邻居发现、ICMPv6 回显，UDP 和 TCP 现在也通过与 IPv4 相同的数据包类在 IPv6 上传输，但没有路由表，因此每个目标都必须位于链路上。没有 SLAAC 或 DHCPv6，除链路本地地址外没有其他地址配置。标准的 .NET 套接字类只能通过 IPv4 建立连接：对于 IPv6 地址，`Connect` 会抛出 `SocketException`（`SocketError.AddressFamilyNotSupported`）。不过，`TcpListener` 或 `UdpClient` 仍能收到链路上 IPv6 主机发往其端口的数据，并且可以作出应答。
- TLS 不属于内核，因为 BCL 的 `SslStream` 会调用 OpenSSL，而内核中没有 OpenSSL。`https://` 改由 Cosmos.Network.Http 包处理（[HTTP 和 HTTPS](#http-and-https)），它只支持 HTTP/1.1，不检查证书吊销，并且与它所基于的标准套接字类一样只能访问 IPv4。
- 没有路由表。有多块网卡时，数据包从其源地址所属的适配器发出。对 TCP 客户端或 ping 的应答使用客户端所访问的地址，因此从该适配器发出；客户端不在它的链路上时，则经由它自己的网关。因此，未配置网关（`Address4.Zero`）的适配器只能应答其链路上的主机。
- 内核主动发送的内容按更简单的规则选择源地址。在 IPv4 上，UDP 数据报或 ping 使用子网包含目标地址的适配器，没有这样的适配器时使用最先配置的那个；UDP 服务器的应答与其他数据报没有区别。TCP 套接字的 `Connect` 始终使用 `NetworkManager.Primary` 的地址，IPv6 上的 UDP 数据报和 ping 也是如此。`NetworkManager.Send` 和不带句柄的 `IPConfig.Enable` 同样走主适配器。
- 驱动工具包撤回的接口会离开管理器的表，但其 IP 配置不会被移除，而且 `NetworkAdapter` 句柄仍按位置索引，因此在撤回之前获取的句柄可能指向后来移入该位置的设备。
- 在 Cosmos 的 `UdpClient` 和 `IcmpClient` 上，`Close()` 和 `Dispose()` 不是同一回事。`Close()` 停止向客户端投递数据，`IcmpClient` 可以通过再次调用 `Connect()` 重新打开；`Dispose()`（包括 `using` 块执行的那一次）会永久停用该客户端，此后其他所有成员都会抛出 `ObjectDisposedException`。
- TCP 没有拥塞控制，也没有选择性确认。无论两端之间的链路多慢，连接都按对端声明的可接收量发送。当某个报文段在到达途中丢失时，连接会在其 32 KiB 接收缓冲区的范围内保留之后到达的报文段，并在丢失的报文段到达后一并确认。它无法告诉对端自己已经持有哪些报文段，因此对端在同一个窗口内丢失多个报文段时，每个往返只能发现其中一个。

<a id="how-it-works"></a>

## 工作原理

你的代码调用标准的 .NET 套接字类，其 PAL 最终落到 `Cosmos.Kernel.Plugs` 中 `Socket` 层级的 [plug](../dev/plugs.md)（`SocketPlug`、`TcpClientPlug`、`TcpListenerPlug`、`UdpClientPlug`、`NetworkStreamPlug`，以及用于 `Dns` 的 `NameResolutionPalPlug`）。这些 plug 再委托给 Cosmos 网络协议栈（基于两个 IP 版本的 TCP 状态机和 UDP 层，IPv4 之下是 ARP 和以太网，IPv6 之下是 ICMPv6 和邻居发现），协议栈通过注册到 `NetworkManager` 的网络设备收发帧：即某个驱动工具包驱动程序发布的接口，E1000E 的或 virtio-net 的。工具包驱动程序收到的帧会在工具包的工作线程上交给协议栈，此时中断保持开启。协议栈用自己的一把锁来保证串行：接收路径在处理一帧期间持有它，其他所有入口（各个客户端、套接字 plug）在访问与接收路径共享的状态时也会获取它。这是一把会阻塞的锁，协议栈等待网络时从不持有它：在它之下碰到一个已被占用的锁，只是一次普通的等待。Cosmos 的 `DhcpClient` 和 `DnsClient` 直接建立在 Cosmos 的 UDP 层之上，其中 `DhcpClient` 只支持 IPv4。

```
TcpClient / TcpListener / UdpClient / NetworkStream     (stock BCL)
        │
Socket plugs                                            (Cosmos.Kernel.Plugs)
        │
Cosmos TCP state machine / UDP                          (Cosmos.Kernel.System.Network)
        │                                    DhcpClient / DnsClient ride UDP directly
IPv4 / ARP and IPv6 / Neighbor Discovery / Ethernet
        │
Network device                                          (e1000e, rtl8168 or virtio-net, over the driver kit)
```

<a id="summary"></a>

## 总结

| 任务 | 调用 |
|---|---|
| 检查网卡是否就绪 | `NetworkManager.DeviceCount`、`NetworkManager.Ready` |
| 列出适配器 | `NetworkManager.GetAdapter(index)` |
| 选择主适配器 | `NetworkManager.Primary` |
| 通过 DHCP 配置 IPv4 | `DhcpClient.SendDiscoverPacket()` |
| 手动配置 IPv4 | `IPConfig.Enable(address, subnetMask, defaultGateway)` |
| 读取适配器的配置 | `NetworkAdapter.IPConfig` |
| 读取 IPv6 链路本地地址 | `NetworkAdapter.LinkLocalAddress` |
| Ping 一个 IPv6 地址 | `Icmpv6Client.Connect(dest)`、`SendEcho()`、`Receive(ref source, timeout)` |
| 发送和接收 UDP 数据报 | `System.Net.Sockets.UdpClient` |
| 连接到 TCP 服务器 | `TcpClient.Connect(address, port)`、`TcpClient.GetStream()` |
| 按名称连接到 TCP 服务器 | `TcpClient.Connect(hostname, port)` |
| 从指定的端口发起连接 | `new TcpClient(new IPEndPoint(IPAddress.Any, port))`、`TcpClient.Connect(address, port)` |
| 接受 TCP 连接 | `TcpListener.Start()`、`Pending()`、`AcceptTcpClient()` |
| 通过 HTTP 或 HTTPS 获取网页 | `HttpClient.Get(requestUri)`、`HttpClient.GetString(requestUri)` |
| 处理 HTTP 请求 | `new HttpListener("http", port)`、`Start()`、`GetContext()` |
| 提供 HTTPS 服务 | `new HttpListener("https", port)`、`HttpListener.HttpsCert` |
| 注册域名服务器 | `DnsConfig.Add(nameserver)` |
| 解析名称 | `Dns.GetHostAddresses(hostNameOrAddress)` |
| 读取一个名称的全部地址记录 | `DnsClient.SendQuery(url)`、`DnsClient.ReceiveAll(timeout)` |
| 发送自己构造的数据包 | `NetworkStack.Send(packet)` |
