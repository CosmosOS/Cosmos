// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Cosmos.TestRunner.Engine.Hosts;
using Cosmos.Tools.Launcher;

namespace Cosmos.Tests.Patcher;

/// <summary>
/// The QMP argument builders of the engine's monitor, the monitor every run
/// opens, and a replug against a QEMU the test plays. The builders take the
/// request split on spaces, as <c>QemuMonitor.RunAsync</c> splits it.
/// </summary>
[Collection("PatcherTests")]
public class QemuMonitorTests
{
    /// <summary>QEMU's answer to a command that returns nothing.</summary>
    private const string Done = "{\"return\":{}}";

    /// <summary>How long a replug is watched for a command it must not send yet.</summary>
    private const int QuietMs = 300;

    /// <summary>Bounds every wait for the monitor, so a broken one fails the test instead of hanging it.</summary>
    private static readonly TimeSpan s_answerTimeout = TimeSpan.FromSeconds(10);

    private static string[] Words(string request) => request.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The event QEMU sends once it deleted the device <paramref name="id"/>.</summary>
    private static string Deleted(string id)
    {
        return $"{{\"event\":\"DEVICE_DELETED\",\"data\":{{\"device\":\"{id}\",\"path\":\"/machine/peripheral/{id}\"}}}}";
    }

    [Fact]
    public void KeyPressArguments_BuildsOneQcode()
    {
        Assert.Equal(
            "{\"keys\":[{\"type\":\"qcode\",\"data\":\"a\"}]}",
            QemuMonitor.KeyPressArguments(["key-press", "a"]).ToJsonString());
    }

    [Theory]
    [InlineData("key-press")]
    [InlineData("key-press a b")]
    public void KeyPressArguments_RejectsOtherWordCounts(string request)
    {
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => QemuMonitor.KeyPressArguments(Words(request)));
        Assert.Equal("the key request takes one key name", ex.Message);
    }

    [Fact]
    public void MouseMoveArguments_BuildsTwoRelativeEvents()
    {
        Assert.Equal(
            "{\"events\":[{\"type\":\"rel\",\"data\":{\"axis\":\"x\",\"value\":10}},{\"type\":\"rel\",\"data\":{\"axis\":\"y\",\"value\":0}}]}",
            QemuMonitor.MouseMoveArguments(["mouse-move", "10", "0"]).ToJsonString());
    }

    [Theory]
    [InlineData("mouse-move 10")]
    [InlineData("mouse-move a 0")]
    public void MouseMoveArguments_RejectsNonIntegers(string request)
    {
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => QemuMonitor.MouseMoveArguments(Words(request)));
        Assert.Equal("the mouse move takes two integers", ex.Message);
    }

    [Theory]
    [InlineData("down", true)]
    [InlineData("up", false)]
    public void MouseButtonArguments_BuildsOneButtonEvent(string state, bool down)
    {
        string expected = down
            ? "{\"events\":[{\"type\":\"btn\",\"data\":{\"down\":true,\"button\":\"left\"}}]}"
            : "{\"events\":[{\"type\":\"btn\",\"data\":{\"down\":false,\"button\":\"left\"}}]}";

        Assert.Equal(expected, QemuMonitor.MouseButtonArguments(["mouse-button", "left", state]).ToJsonString());
    }

    [Fact]
    public void MouseButtonArguments_RejectsOtherStates()
    {
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => QemuMonitor.MouseButtonArguments(Words("mouse-button left pressed")));
        Assert.Equal("the mouse button takes a button name and down or up", ex.Message);
    }

    [Fact]
    public void PciPlugArguments_BuildsADeviceAddBehindThePort()
    {
        Assert.Equal(
            "{\"driver\":\"virtio-blk-pci\",\"drive\":\"vblkdisk0p1\",\"bus\":\"rp0\",\"id\":\"vblk0p1\"}",
            QemuMonitor.PciPlugArguments("vblkdisk0p1", "rp0", "vblk0p1").ToJsonString());
    }

    [Fact]
    public void PciUnplugArguments_BuildsADeviceDel()
    {
        Assert.Equal("{\"id\":\"vblk0\"}", QemuMonitor.PciUnplugArguments("vblk0").ToJsonString());
    }

    // QEMU deletes a pulled disk, and lets go of its image's write lock, some
    // time after the guest saw it leave. A replug that does not wait for it
    // is refused with: Failed to get "write" lock.
    [Theory]
    [InlineData(DiskKind.VirtioBlk, QemuMonitor.PciUnplugRequest, QemuMonitor.PciPlugRequest, "vblk0")]
    [InlineData(DiskKind.Usb, QemuMonitor.UsbUnplugRequest, QemuMonitor.UsbPlugRequest, "usbstick0")]
    public async Task DispatchAsync_ReplugWaitsUntilThePulledDiskIsDeleted(DiskKind kind, string unplugRequest, string plugRequest, string deviceId)
    {
        await using QemuMonitor monitor = QemuMonitor.For([new DiskAttachment { Path = "disk.img", Kind = kind, HotPlug = kind == DiskKind.VirtioBlk }], null);
        using FakeQemu qemu = await FakeQemu.ConnectAsync(monitor);

        Task unplug = QemuMonitor.DispatchAsync(monitor, unplugRequest, CancellationToken.None);
        await qemu.AnswerAsync("device_del", Done);
        await unplug.WaitAsync(s_answerTimeout);

        Task plug = QemuMonitor.DispatchAsync(monitor, plugRequest, CancellationToken.None);
        Task<string?> next = qemu.ReadCommandAsync();
        await qemu.SendAsync("{\"event\":\"DEVICE_DELETED\",\"data\":{\"path\":\"/machine/peripheral/other/virtio-backend\"}}");
        await qemu.SendAsync(Deleted("other"));
        await Task.WhenAny(next, Task.Delay(QuietMs));
        Assert.False(next.IsCompleted, "the replug opened the image before QEMU deleted the pulled disk");

        await qemu.SendAsync(Deleted(deviceId));
        Assert.Contains("drive_add", await next);
        await qemu.SendAsync("{\"return\":\"OK\\r\\n\"}");
        await qemu.AnswerAsync("device_add", Done);
        await plug.WaitAsync(s_answerTimeout);
    }

    // The event can also come before the replug is asked for, ahead of the
    // reply to the unplug: nothing is left to wait for then.
    [Theory]
    [InlineData(DiskKind.VirtioBlk, QemuMonitor.PciUnplugRequest, QemuMonitor.PciPlugRequest, "vblk0")]
    [InlineData(DiskKind.Usb, QemuMonitor.UsbUnplugRequest, QemuMonitor.UsbPlugRequest, "usbstick0")]
    public async Task DispatchAsync_ReplugGoesAheadWhenThePulledDiskIsDeleted(DiskKind kind, string unplugRequest, string plugRequest, string deviceId)
    {
        await using QemuMonitor monitor = QemuMonitor.For([new DiskAttachment { Path = "disk.img", Kind = kind, HotPlug = kind == DiskKind.VirtioBlk }], null);
        using FakeQemu qemu = await FakeQemu.ConnectAsync(monitor);

        Task unplug = QemuMonitor.DispatchAsync(monitor, unplugRequest, CancellationToken.None);
        await qemu.AnswerAsync("device_del", Deleted(deviceId), Done);
        await unplug.WaitAsync(s_answerTimeout);

        Task plug = QemuMonitor.DispatchAsync(monitor, plugRequest, CancellationToken.None);
        await qemu.AnswerAsync("human-monitor-command", "{\"return\":\"OK\\r\\n\"}");
        await qemu.AnswerAsync("device_add", Done);
        await plug.WaitAsync(s_answerTimeout);
    }

    // A stick goes back on the bus the command line put it on and, on the
    // EHCI and OHCI, on the root port it left; the xHCI picks its own.
    [Fact]
    public void UsbPlugArguments_BuildsADeviceAddOnTheControllersBus()
    {
        Assert.Equal(
            "{\"driver\":\"usb-storage\",\"drive\":\"usbdisk0p1\",\"bus\":\"usbxhci0.0\",\"id\":\"usbstick0p1\"}",
            QemuMonitor.UsbPlugArguments("usbdisk0p1", "usbxhci0.0", null, "usbstick0p1").ToJsonString());
        Assert.Equal(
            "{\"driver\":\"usb-storage\",\"drive\":\"usbdisk0p1\",\"bus\":\"usbehci0.0\",\"id\":\"usbstick0p1\",\"port\":\"3\"}",
            QemuMonitor.UsbPlugArguments("usbdisk0p1", "usbehci0.0", "3", "usbstick0p1").ToJsonString());
    }

    // The replugged keyboard must be the device the boot-time one was: the
    // same bus, the same port where the controller pins one (behind the hub
    // on the hub cell) and the same usb_version when the launcher set one.
    [Fact]
    public void UsbKeyboardPlugArguments_RepeatsTheBusThePortAndTheVersion()
    {
        Assert.Equal(
            "{\"driver\":\"usb-kbd\",\"bus\":\"usbxhci0.0\",\"id\":\"usbkbd0p1\"}",
            QemuMonitor.UsbKeyboardPlugArguments("usbxhci0.0", null, QemuLauncher.DefaultUsbDeviceVersion, "usbkbd0p1").ToJsonString());
        Assert.Equal(
            "{\"driver\":\"usb-kbd\",\"bus\":\"usbohci0.0\",\"id\":\"usbkbd0p1\",\"port\":\"1.1\"}",
            QemuMonitor.UsbKeyboardPlugArguments("usbohci0.0", "1.1", QemuLauncher.DefaultUsbDeviceVersion, "usbkbd0p1").ToJsonString());
        Assert.Equal(
            "{\"driver\":\"usb-kbd\",\"bus\":\"usbehci0.0\",\"id\":\"usbkbd0p2\",\"port\":\"1\",\"usb_version\":1}",
            QemuMonitor.UsbKeyboardPlugArguments("usbehci0.0", "1", QemuLauncher.FullSpeedUsbDeviceVersion, "usbkbd0p2").ToJsonString());
    }

    // A run on another controller gets a monitor the same way, and what For
    // wired is what the replug arguments, built above, repeat: that
    // controller's bus, the keyboard's port behind the hub and its version.
    // A swapped or dropped argument would otherwise show only at the replug
    // step of a CI cell, minutes in, as QEMU's "Bus 'usbxhci0.0' not found".
    [Fact]
    public async Task For_TakesTheUsbHostControllerOfTheRun()
    {
        await using QemuMonitor monitor = QemuMonitor.For([], "usb-kbd", UsbHostControllerModel.Ohci, QemuLauncher.FullSpeedUsbDeviceVersion, usbHub: true);

        Assert.NotNull(monitor);
        Assert.True(monitor.Port > 0);
        Assert.Equal("usbohci0.0", monitor.UsbBus);
        Assert.Equal("1.1", monitor.KeyboardPort);
        Assert.Equal(QemuLauncher.FullSpeedUsbDeviceVersion, monitor.UsbDeviceVersion);
    }

    // The defaults are the xHCI, which picks its own ports, at QEMU's own
    // device version, left unsaid on the replug.
    [Fact]
    public async Task For_DefaultsToTheXhciWithNoPinnedPort()
    {
        await using QemuMonitor monitor = QemuMonitor.For([], null);

        Assert.Equal("usbxhci0.0", monitor.UsbBus);
        Assert.Null(monitor.KeyboardPort);
        Assert.Equal(QemuLauncher.DefaultUsbDeviceVersion, monitor.UsbDeviceVersion);
    }

    // The input requests need a monitor on a cell with no USB device, so a
    // run attaching nothing gets one too, listening before QEMU is launched.
    [Fact]
    public async Task For_OpensAMonitorForEveryRun()
    {
        await using QemuMonitor monitor = QemuMonitor.For([], null);

        Assert.NotNull(monitor);
        Assert.True(monitor.Port > 0);
    }

    /// <summary>QEMU's side of the monitor connection: reads the monitor's commands and sends what the test decides.</summary>
    private sealed class FakeQemu : IDisposable
    {
        private readonly TcpClient _client;
        private readonly StreamReader _commands;
        private readonly StreamWriter _messages;

        private FakeQemu(TcpClient client)
        {
            _client = client;
            _commands = new StreamReader(client.GetStream());
            _messages = new StreamWriter(client.GetStream()) { AutoFlush = true };
        }

        /// <summary>Connects to <paramref name="monitor"/> as QEMU does at startup, greeting and capabilities included.</summary>
        public static async Task<FakeQemu> ConnectAsync(QemuMonitor monitor)
        {
            TcpClient client = new();
            await client.ConnectAsync(IPAddress.Loopback, monitor.Port);
            FakeQemu qemu = new(client);
            monitor.Attach(CancellationToken.None);
            await qemu.SendAsync("{\"QMP\":{}}");
            await qemu.AnswerAsync("qmp_capabilities", Done);
            return qemu;
        }

        public Task<string?> ReadCommandAsync()
        {
            return _commands.ReadLineAsync().WaitAsync(s_answerTimeout);
        }

        public Task SendAsync(string message)
        {
            return _messages.WriteLineAsync(message);
        }

        /// <summary>Reads the next command, checks its name and sends <paramref name="messages"/>.</summary>
        public async Task AnswerAsync(string command, params string[] messages)
        {
            Assert.Contains($"\"execute\":\"{command}\"", await ReadCommandAsync());
            foreach (string message in messages)
            {
                await SendAsync(message);
            }
        }

        public void Dispose()
        {
            _client.Dispose();
        }
    }
}
