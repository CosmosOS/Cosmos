// This code is licensed under the BSD 3-Clause license (see LICENSE for details)


namespace Cosmos.Kernel.Core.Memory;

// The allocator transfers exclusive ownership of one page. Its supervisor alias
// remains accessible while the private process root is inactive. Dispose must
// scrub the frame before returning it to the allocator and be idempotent.
internal abstract class ProcessFrame : IDisposable
{
    internal abstract ulong PhysicalAddress { get; }
    internal abstract Span<byte> Bytes { get; }
    public abstract void Dispose();
}

internal interface IProcessFrameAllocator
{
    ProcessFrame? Allocate();
}

internal sealed class KernelProcessFrameAllocator : IProcessFrameAllocator
{
    public ProcessFrame? Allocate()
    {
        var frame = new KernelFrame();
        return frame.TryAllocate() ? frame : null;
    }

    private sealed unsafe class KernelFrame : ProcessFrame
    {
        private byte* _address;

        internal bool TryAllocate()
        {
            _address = (byte*)PageAllocator.AllocPages(PageType.Unmanaged, 1, zero: true);
            return _address != null;
        }

        internal override ulong PhysicalAddress => _address != null ?
            PageAllocator.VirtualToPhysical((ulong)_address) :
            throw new ObjectDisposedException(nameof(KernelFrame));

        internal override Span<byte> Bytes => _address != null ?
            new Span<byte>(_address, (int)PageAllocator.PageSize) :
            throw new ObjectDisposedException(nameof(KernelFrame));

        public override void Dispose()
        {
            if (_address == null)
            {
                return;
            }
            Bytes.Clear();
            PageAllocator.Free(_address);
            _address = null;
        }
    }
}
