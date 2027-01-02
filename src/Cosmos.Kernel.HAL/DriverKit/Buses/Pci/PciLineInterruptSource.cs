// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.HAL.DriverKit.Interrupts;
using SchedSpinLock = Cosmos.Kernel.Core.Scheduler.SpinLock;

namespace Cosmos.Kernel.HAL.DriverKit.Buses.Pci;

/// <summary>
/// A PCI function's legacy interrupt line: the input of the interrupt
/// controller its pin reaches, found when the function is described through
/// the host's <see cref="PciLineRouting"/>. Not routable when the function has
/// no pin, when the host has no routing (ARM64) or the firmware describes no
/// route, and then a driver polls. The Interrupt Line register plays no part:
/// it names an input of the 8259, which the kernel masks.
/// </summary>
/// <remarks>
/// The line may be shared, so the function is masked at its own end, with the
/// INTx disable bit of its Command register: the other functions of the line
/// keep their interrupts. A function older than PCI 2.3 lacks the bit, gets
/// its line alone and is masked at the controller. Connection state lives
/// under one IRQ-safe lock.
/// </remarks>
internal sealed class PciLineInterruptSource : InterruptSource, IPciLineMember
{
    /// <summary>INTA# in the interrupt pin register.</summary>
    private const byte FirstPin = 1;
    /// <summary>INTD# in the interrupt pin register; higher values are reserved.</summary>
    private const byte LastPin = 4;

    private readonly PciAccess _access;
    private readonly PciLineRouting? _routing;
    private readonly PciLineRoute _route;
    private readonly bool _hasRoute;
    private SchedSpinLock _lock;
    private InterruptTrampoline? _trampoline;
    private volatile bool _connected;
    private bool _canDisable;

    /// <summary>Creates the source and resolves its line. Thread context.</summary>
    /// <param name="access">The function.</param>
    /// <param name="routing">The host's line routing, or null when it has none.</param>
    internal PciLineInterruptSource(PciAccess access, PciLineRouting? routing)
    {
        _access = access;
        _routing = routing;
        if (routing is not null && access.InterruptPin is >= FirstPin and <= LastPin)
        {
            _hasRoute = routing.TryResolve(access.Bus, access.Device, (byte)(access.InterruptPin - FirstPin), out _route);
        }
    }

    /// <inheritdoc/>
    string IPciLineMember.Name => _trampoline?.Node.Path ?? Describe();

    /// <inheritdoc/>
    bool IPciLineMember.ReportsAssertion => _canDisable;

    /// <inheritdoc/>
    bool IPciLineMember.IsAsserting => _access.IsAssertingInterrupt;

    /// <inheritdoc/>
    public override string Describe()
    {
        return _hasRoute ? $"line {_route.Line}" : "line (none)";
    }

    /// <inheritdoc/>
    protected override bool TryConnectCore(InterruptTrampoline trampoline)
    {
        if (_routing is null || !_hasRoute || !InterruptManager.IsControllerInitialized)
        {
            return false;
        }

        using (_lock.AcquireIrqSafe())
        {
            if (_connected)
            {
                return false;
            }

            _trampoline = trampoline;
            _connected = true;
        }

        // The function stays off the line until it is on it. The bit read
        // back says whether the function has it at all.
        _access.SetInterruptDisable(true);
        _canDisable = _access.IsInterruptDisabled;
        if (_routing.TryConnect(_route, this))
        {
            _access.SetInterruptDisable(false);
            return true;
        }

        ClearConnection();
        return false;
    }

    /// <inheritdoc/>
    protected override void MaskCore()
    {
        if (!_connected || _routing is null)
        {
            return;
        }

        if (_canDisable)
        {
            _access.SetInterruptDisable(true);
        }
        else
        {
            _routing.MaskLine(_route.Line);
        }
    }

    /// <inheritdoc/>
    protected override void UnmaskCore()
    {
        if (!_connected || _routing is null)
        {
            return;
        }

        if (_canDisable)
        {
            _access.SetInterruptDisable(false);
        }
        else
        {
            _routing.UnmaskLine(_route.Line);
        }
    }

    /// <inheritdoc/>
    protected override void DisconnectCore()
    {
        if (!_connected || _routing is null)
        {
            return;
        }

        _access.SetInterruptDisable(true);
        _routing.Disconnect(_route, this);
        ClearConnection();
    }

    /// <inheritdoc/>
    void IPciLineMember.Deliver()
    {
        InterruptTrampoline? trampoline;
        using (_lock.AcquireIrqSafe())
        {
            trampoline = _trampoline;
        }

        trampoline?.Invoke(synthetic: false);
    }

    /// <inheritdoc/>
    void IPciLineMember.Silence()
    {
        _access.SetInterruptDisable(true);
    }

    private void ClearConnection()
    {
        using (_lock.AcquireIrqSafe())
        {
            _trampoline = null;
            _connected = false;
        }
    }
}
