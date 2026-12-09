//#define COSMOSDEBUG
using System;

namespace Cosmos.Kernel.Core.Memory;

/// <summary>
/// MemoryBlock class. Used to read and write to memory blocks.
/// </summary>
internal class MemoryBlock
{
    /// <summary>
    /// Memory block base address.
    /// </summary>
    public readonly ulong Base;
    /// <summary>
    /// Memory block size.
    /// </summary>
    public readonly uint Size;

    /// <summary>
    /// Bytes memory block.
    /// </summary>
    public readonly MemoryBlock08 Bytes;
    /// <summary>
    /// Words memory block.
    /// </summary>
    public readonly MemoryBlock16 Words;
    /// <summary>
    /// DWords memory block.
    /// </summary>
    public readonly MemoryBlock32 DWords;

    /// <summary>
    /// The block as bytes, at most <see cref="int.MaxValue"/> of them: how the
    /// layers above Core, which compile without unsafe code, read and write
    /// it. Allocation-free.
    /// </summary>
    public unsafe Span<byte> Span => new((void*)Base, (int)Math.Min(Size, int.MaxValue));

    /// <summary>
    /// Create new instance of the <see cref="MemoryBlock"/> class.
    /// </summary>
    /// <param name="aBase">A base.</param>
    /// <param name="aByteSize">A size.</param>
    public MemoryBlock(ulong aBase, uint aByteSize)
    {
        Base = aBase;
        Size = aByteSize;
        Bytes = new MemoryBlock08(aBase, aByteSize);
        Words = new MemoryBlock16(aBase, aByteSize);
        DWords = new MemoryBlock32(aBase, aByteSize);
    }

    /// <summary>
    /// The block as values of <typeparamref name="T"/>, as many as fit, at
    /// most <see cref="int.MaxValue"/>. Allocation-free.
    /// </summary>
    /// <typeparam name="T">The element type, an unmanaged struct such as a descriptor.</typeparam>
    public unsafe Span<T> AsSpan<T>() where T : unmanaged
    {
        return new Span<T>((void*)Base, (int)Math.Min(Size / (uint)sizeof(T), int.MaxValue));
    }

    //TODO: Fill all these methods with fast ASM
    //TODO: Make an attribute that can be applied to methods to tell the copmiler to inline them to save
    // the overhead of a call on operations like this.
    // Need to check bounds for 16 and 32 better so offset cannot be size - 1 and then the 4 bytes write past the end
    /// <summary>
    /// Get and set memory block.
    /// </summary>
    /// <param name="aByteOffset">A byte offset.</param>
    /// <returns>uint value.</returns>
    /// <exception cref="Exception">Thrown on memory access violation.</exception>
    public unsafe uint this[uint aByteOffset]
    {
        get
        {
            if (aByteOffset >= Size)
            {
                throw new InvalidOperationException("Memory access violation");
            }
            return *(uint*)(Base + aByteOffset);
        }
        set
        {
            if (aByteOffset >= Size)
            {
                throw new InvalidOperationException("Memory access violation");
            }
            (*(uint*)(Base + aByteOffset)) = value;
        }
    }

    /// <summary>
    /// Fill memory block.
    /// </summary>
    /// <param name="aData">A data to fill.</param>
    public void Fill(uint aData)
    {
        //Fill(0, Size / 4, aData);
        Fill(0, Size, aData);
    }

    /// <summary>
    /// Fill memory block.
    /// </summary>
    /// <param name="aByteOffset">A start.</param>
    /// <param name="aCount">A count.</param>
    /// <param name="aData">A data.</param>
    public unsafe void Fill(uint aByteOffset, uint aCount, uint aData)
    {
        // TODO thow exception if aStart and aCount are not in bound. I've tried to do this but Bochs dies :-(
        uint* xDest = (uint*)(Base + aByteOffset);
        MemoryOp.MemSet(xDest, aData, (int)aCount);
    }

    /// <summary>
    /// Fill memory block with a value. The filling is integer aligned
    /// </summary>
    /// <param name="aByteOffset">Byte offset from Base</param>
    /// <param name="aCount">Number of integers to fill</param>
    /// <param name="aData">Value to fill memory block with</param>
    public unsafe void Fill(int aByteOffset, int aCount, int aData)
    {
        // TODO thow exception if aStart and aCount are not in bound. I've tried to do this but Bochs dies :-(
        int* xDest = (int*)(Base + (uint)aByteOffset);
        MemoryOp.MemSet((uint*)xDest, (uint)aData, (int)aCount);
    }

    /// <summary>
    /// Fill data to memory block.
    /// </summary>
    /// <param name="aData">Data to fill the memory block with.</param>
    public void Fill(byte aData)
    {
        Fill(0, Size, aData);
    }

    /// <summary>
    /// Fill data to memory block.
    /// </summary>
    /// <param name="aData">Data to fill the memory block with.</param>
    public void Fill(ushort aData)
    {
        Fill(0, Size, aData);
    }

    /// <summary>
    /// Fill data to memory block.
    /// </summary>
    /// <param name="aByteOffset">Starting point offset in bytes</param>
    /// <param name="aCount">Data size.</param>
    /// <param name="aData">A data to fill memory block with.</param>
    public unsafe void Fill(uint aByteOffset, uint aCount, ushort aData)
    {
        // TODO thow exception if aStart and aCount are not in bound. I've tried to do this but Bochs dies :-(
        ushort* xDest = (ushort*)(Base + aByteOffset);
        MemoryOp.MemSet((uint*)xDest, aData, (int)aCount);
    }

    /// <summary>
    /// Fill data to memory block.
    /// </summary>
    /// <param name="aByteOffset">Starting point offset in bytes</param>
    /// <param name="aCount">Data size.</param>
    /// <param name="aData">A data to fill memory block with.</param>
    public unsafe void Fill(uint aByteOffset, uint aCount, byte aData)
    {
        // TODO thow exception if aStart and aCount are not in bound. I've tried to do this but Bochs dies :-(
        byte* xDest = (byte*)(Base + aByteOffset);
        MemoryOp.MemSet(xDest, aData, (int)aCount);
    }

    /// <summary>
    /// Copy data from the buffer to the start of the memory block.
    /// </summary>
    /// <param name="aData">A data buffer array.</param>
    /// <exception cref="OverflowException">Thrown if aData length in greater then Int32.MaxValue.</exception>
    public unsafe void Copy(uint[] aData)
    {
        Copy(0, aData, 0, aData.Length);
    }

    /// <summary>
    /// Copy data from the buffer array to the memory block.
    /// </summary>
    /// <param name="aByteOffset">Starting point offset in bytes</param>
    /// <param name="aData">A data buffer array.</param>
    /// <param name="aIndex">A staring index in the source data buffer array.</param>
    /// <param name="aCount">Number of bytes to copy.</param>
    unsafe public void Copy(uint aByteOffset, uint[] aData, int aIndex, int aCount)
    {
        // TODO thow exception if aStart and aCount are not in bound. I've tried to do this but Bochs dies :-(
        uint* xDest = (uint*)(Base + aByteOffset);

        fixed (uint* aDataPtr = aData)
        {
            MemoryOp.MemCopy((byte*)xDest, (byte*)(aDataPtr + aIndex), aCount);
        }
    }

    /// <summary>
    /// Copy data from the buffer to the start of the memory block.
    /// </summary>
    /// <param name="aData">A data buffer array.</param>
    /// <exception cref="OverflowException">Thrown if aData length in greater then Int32.MaxValue.</exception>
    public void Copy(byte[] aData)
    {
        Copy(0, aData, 0, aData.Length);
    }

    /// <summary>
    /// Copy data from the buffer array to the memory block.
    /// </summary>
    /// <param name="aByteOffset">Starting point offset in bytes</param>
    /// <param name="aData">A data buffer array.</param>
    /// <param name="aIndex">A staring index in the source data buffer array.</param>
    /// <param name="aCount">Number of bytes to copy.</param>
    public unsafe void Copy(int aByteOffset, byte[] aData, int aIndex, int aCount)
    {
        // TODO thow exception if aStart and aCount are not in bound. I've tried to do this but Bochs dies :-(
        int* xDest = (int*)(Base + (uint)aByteOffset);
        fixed (byte* aDataPtr = aData)
        {
            MemoryOp.MemCopy((byte*)xDest, (byte*)(aDataPtr + aIndex), aCount);
        }
    }

    /// <summary>
    /// Copy data from the buffer to the start of the memory block.
    /// </summary>
    /// <param name="aData">A data buffer array.</param>
    /// <exception cref="OverflowException">Thrown if aData length in greater then Int32.MaxValue.</exception>
    public void Copy(int[] aData)
    {
        Copy(0, aData, 0, aData.Length);
    }

    /// <summary>
    /// Copy data from the buffer array to the start of the memory block.
    /// </summary>
    /// <param name="aData">A data buffer array.</param>
    /// <param name="aIndex">A staring index in the source data buffer array.</param>
    /// <param name="aCount">Number of integers to copy.</param>
    /// <exception cref="OverflowException">Thrown if aData length in greater then Int32.MaxValue.</exception>
    public void Copy(int[] aData, int aIndex, int aCount)
    {
        if (aIndex < 0 || aCount < 0 || aIndex > aData.Length || aCount > aData.Length - aIndex)
        {
            throw new ArgumentOutOfRangeException(nameof(aCount), "Requested source slice exceeds the source array.");
        }
        Copy(0, aData, aIndex, aCount);
    }

    /// <summary>
    /// Copy data from the buffer array to the memory block.
    /// </summary>
    /// <param name="aByteOffset">Starting point offset in bytes</param>
    /// <param name="aData">A data buffer array.</param>
    /// <param name="aIndex">A staring index in the source data buffer array.</param>
    /// <param name="aCount">Number of integers to copy.</param>
    public unsafe void Copy(int aByteOffset, int[] aData, int aIndex, int aCount)
    {
        // TODO thow exception if aStart and aCount are not in bound. I've tried to do this but Bochs dies :-(
        int* xDest = (int*)(Base + (uint)aByteOffset);
        fixed (int* aDataPtr = aData)
        {
            MemoryOp.MemCopy((byte*)xDest, (byte*)(aDataPtr + aIndex), aCount);
        }
    }

    /// <summary>
    /// Copies data from the memory block to the specified array.
    /// </summary>
    /// <param name="aByteOffset">The byte offset in the memory block from which to start copying.</param>
    /// <param name="aData">The array into which data will be copied.</param>
    /// <param name="aIndex">The starting index in the array where data will be copied.</param>
    /// <param name="aCount">The number of elements to copy.</param>
    public unsafe void Get(int aByteOffset, int[] aData, int aIndex, int aCount)
    {
        int* xSource = (int*)(Base + (uint)aByteOffset);
        fixed (int* aDataPtr = aData)
        {
            MemoryOp.MemCopy((byte*)(aDataPtr + aIndex), (byte*)xSource, aCount);
        }
    }

    /// <summary>
    /// Copies a specified number of bytes from the memory block into an array.
    /// </summary>
    /// <param name="aByteOffset">The byte offset in the memory block from where the copy starts.</param>
    /// <param name="aData">The array where the data will be copied to.</param>
    /// <param name="aIndex">The starting index in the destination array.</param>
    /// <param name="aCount">The number of bytes to copy.</param>
    public unsafe void Get(int aByteOffset, byte[] aData, int aIndex, int aCount)
    {
        byte* xSource = (byte*)(Base + (uint)aByteOffset);
        fixed (byte* aDataPtr = aData)
        {
            MemoryOp.MemCopy((byte*)(aDataPtr + aIndex), xSource, aCount);
        }
    }

    /// <summary>
    /// Move bytes array down the memory block.
    /// </summary>
    /// <param name="aDest">Destination location.</param>
    /// <param name="aSrc">Sourcs location.</param>
    /// <param name="aCount">Number of bytes to move.</param>
    public unsafe void MoveDown(uint aDest, uint aSrc, uint aCount)
    {
        byte* xDest = (byte*)(Base + aDest);
        byte* xSrc = (byte*)(Base + aSrc);
        MemoryOp.MemCopy(xDest, xSrc, (int)aCount);
    }

    /// <summary>
    /// Moves bytes safely within the block, including overlapping upward moves.
    /// </summary>
    /// <param name="aDest">Destination byte offset.</param>
    /// <param name="aSrc">Source byte offset.</param>
    /// <param name="aCount">Number of bytes to move.</param>
    /// <exception cref="ArgumentOutOfRangeException">The source or destination extends beyond this block.</exception>
    public unsafe void MoveUp(uint aDest, uint aSrc, uint aCount)
    {
        if (aSrc > Size || aDest > Size || aCount > Size - aSrc || aCount > Size - aDest)
        {
            throw new ArgumentOutOfRangeException(nameof(aCount), "Memory move must remain within this block.");
        }

        byte* source = (byte*)(Base + aSrc);
        byte* destination = (byte*)(Base + aDest);
        if (aDest <= aSrc)
        {
            for (uint index = 0; index < aCount; index++)
            {
                destination[index] = source[index];
            }
        }
        else
        {
            // Copy from the end so moving toward higher addresses cannot
            // overwrite source bytes that have not yet been read.
            for (uint remaining = aCount; remaining != 0; remaining--)
            {
                destination[remaining - 1] = source[remaining - 1];
            }
        }
    }

    #region ReadWrite
    /// <summary>
    /// Read 8-bit from the memory block.
    /// </summary>
    /// <param name="aBuffer">A buffer to write the data to.</param>
    /// <exception cref="OverflowException">Thrown if aBuffer length in greater then Int32.MaxValue.</exception>
    /// <exception cref="Exception">Thrown on memory access violation.</exception>
    public unsafe void Read8(byte[] aBuffer)
    {
        if (aBuffer.Length >= Size)
        {
            throw new InvalidOperationException("Memory access violation");
        }
        for (int i = 0; i < aBuffer.Length; i++)
        {
            aBuffer[i] = *((byte*)Base + i);
        }
    }

    /// <summary>
    /// Write 8-bit to the memory block.
    /// </summary>
    /// <param name="aBuffer">A buffer to be written to the memory block.</param>
    /// <exception cref="OverflowException">Thrown if aBuffer length in greater then Int32.MaxValue.</exception>
    /// <exception cref="Exception">Thrown on memory access violation.</exception>
    public unsafe void Write8(byte[] aBuffer)
    {
        if (aBuffer.Length >= Size)
        {
            throw new InvalidOperationException("Memory access violation");
        }
        for (int i = 0; i < aBuffer.Length; i++)
        {
            *((byte*)Base + i) = aBuffer[i];
        }
    }

    /// <summary>
    /// Read 16-bit from the memory block.
    /// </summary>
    /// <param name="aBuffer">A buffer to write the data to.</param>
    /// <exception cref="OverflowException">Thrown if aBuffer length in greater then Int32.MaxValue.</exception>
    /// <exception cref="Exception">Thrown on memory access violation.</exception>
    public unsafe void Read16(ushort[] aBuffer)
    {
        if (aBuffer.Length >= Size)
        {
            throw new InvalidOperationException("Memory access violation");
        }
        for (int i = 0; i < aBuffer.Length; i++)
        {
            aBuffer[i] = *((ushort*)Base + i);
        }
    }

    /// <summary>
    /// Write 16-bit to the memory block.
    /// </summary>
    /// <param name="aBuffer">A buffer to be written to the memory block.</param>
    /// <exception cref="OverflowException">Thrown if aBuffer length in greater then Int32.MaxValue.</exception>
    /// <exception cref="Exception">Thrown on memory access violation.</exception>
    public unsafe void Write16(ushort[] aBuffer)
    {
        if (aBuffer.Length >= Size)
        {
            throw new InvalidOperationException("Memory access violation");
        }
        for (int i = 0; i < aBuffer.Length; i++)
        {
            *((ushort*)Base + i) = aBuffer[i];
        }
    }

    /// <summary>
    /// Read 32-bit from the memory block.
    /// </summary>
    /// <param name="aBuffer">A buffer to write the data to.</param>
    /// <exception cref="OverflowException">Thrown if aBuffer length in greater then Int32.MaxValue.</exception>
    /// <exception cref="Exception">Thrown on memory access violation.</exception>
    public unsafe void Read32(uint[] aBuffer)
    {
        if (aBuffer.Length >= Size)
        {
            throw new InvalidOperationException("Memory access violation");
        }
        for (int i = 0; i < aBuffer.Length; i++)
        {
            aBuffer[i] = *((uint*)Base + i);
        }
    }

    /// <summary>
    /// Write 32-bit to the memory block.
    /// </summary>
    /// <param name="aBuffer">A buffer to be written to the memory block.</param>
    /// <exception cref="OverflowException">Thrown if aBuffer length in greater then Int32.MaxValue.</exception>
    /// <exception cref="Exception">Thrown on memory access violation.</exception>
    public unsafe void Write32(uint[] aBuffer)
    {
        if (aBuffer.Length >= Size)
        {
            throw new InvalidOperationException("Memory access violation");
        }
        for (int i = 0; i < aBuffer.Length; i++)
        {
            *((uint*)Base + i) = aBuffer[i];
        }
    }
    #endregion ReadWrite

    /// <summary>
    /// Convert part for the memory block to array.
    /// </summary>
    /// <param name="aStart">A starting position of the data at the source memory block.</param>
    /// <param name="aIndex">A index to be the staring index at the destination array.</param>
    /// <param name="aCount">Number of bytes to get.</param>
    /// <returns>uint array.</returns>
    public unsafe uint[] ToArray(int aStart, int aIndex, int aCount)
    {
        uint* xDest = (uint*)(Base + (uint)aStart);
        uint[] array = new uint[aCount];
        fixed (uint* aArrayPtr = array)
        {
            MemoryOp.MemCopy(aArrayPtr + aIndex, xDest, aCount);
        }
        return array;
    }

    /// <summary>
    /// Convert the memory block to array.
    /// </summary>
    /// <returns>uint array.</returns>
    public uint[] ToArray()
    {
        return ToArray(0, 0, (int)Size);
    }

}

/// <summary>
/// MemoryBlock08 class.
/// </summary>
internal class MemoryBlock08
{
    /// <summary>
    /// Base.
    /// </summary>
    public readonly ulong Base;
    /// <summary>
    /// Size.
    /// </summary>
    public readonly uint Size;

    /// <summary>
    /// Create new instance of the <see cref="MemoryBlock08"/> class.
    /// </summary>
    /// <param name="aBase">A base.</param>
    /// <param name="aSize">A size.</param>
    internal MemoryBlock08(ulong aBase, uint aSize)
    {
        Base = aBase;
        Size = aSize;
    }

    /// <summary>
    /// Get and set memory block.
    /// </summary>
    /// <param name="aByteOffset">A byte offset.</param>
    /// <returns>byte value.</returns>
    /// <exception cref="Exception">Thrown on memory access violation.</exception>
    public unsafe byte this[uint aByteOffset]
    {
        get
        {
            if (aByteOffset >= Size)
            {
                throw new InvalidOperationException("Memory access violation");
            }
            return *(byte*)(Base + aByteOffset);
        }
        set
        {
            if (aByteOffset >= Size)
            {
                throw new InvalidOperationException("Memory access violation");
            }
            (*(byte*)(Base + aByteOffset)) = value;
        }
    }
}

/// <summary>
/// MemoryBlock16 class.
/// </summary>
internal class MemoryBlock16
{
    /// <summary>
    /// Base.
    /// </summary>
    public readonly ulong Base;
    /// <summary>
    /// Size.
    /// </summary>
    public readonly uint Size;

    /// <summary>
    /// Create new instance of the <see cref="MemoryBlock16"/> class.
    /// </summary>
    /// <param name="aBase">A base.</param>
    /// <param name="aSize">A size.</param>
    internal MemoryBlock16(ulong aBase, uint aSize)
    {
        Base = aBase;
        Size = aSize;
    }

    /// <summary>
    /// Get and set memory block.
    /// </summary>
    /// <param name="aByteOffset">Byte offset from start of memory block</param>
    /// <returns>ushort value.</returns>
    /// <exception cref="Exception">Thrown on memory access violation.</exception>
    public unsafe ushort this[uint aByteOffset]
    {
        get
        {
            if (aByteOffset >= Size)
            {
                throw new InvalidOperationException("Memory access violation");
            }
            return *(ushort*)(Base + aByteOffset);
        }
        set
        {
            if (aByteOffset >= Size)
            {
                throw new InvalidOperationException("Memory access violation");
            }
            (*(ushort*)(Base + aByteOffset)) = value;
        }
    }

}

/// <summary>
/// MemoryBlock32 class.
/// </summary>
internal class MemoryBlock32
{
    /// <summary>
    /// Base.
    /// </summary>
    public readonly ulong Base;
    /// <summary>
    /// Size.
    /// </summary>
    public readonly uint Size;

    /// <summary>
    /// Create new instance of the <see cref="MemoryBlock32"/> class.
    /// </summary>
    /// <param name="aBase">A base.</param>
    /// <param name="aSize">A size.</param>
    internal MemoryBlock32(ulong aBase, uint aSize)
    {
        Base = aBase;
        Size = aSize;
    }

    /// <summary>
    /// Get and set memory block.
    /// </summary>
    /// <param name="aByteOffset">A byte offset.</param>
    /// <returns>uint value.</returns>
    /// <exception cref="Exception">Thrown on memory access violation.</exception>
    public unsafe uint this[uint aByteOffset]
    {
        get
        {
            if (aByteOffset >= Size)
            {
                throw new InvalidOperationException("Memory access violation");
            }
            return *(uint*)(Base + aByteOffset);
        }
        set
        {
            if (aByteOffset >= Size)
            {
                throw new InvalidOperationException("Memory access violation");
            }
            (*(uint*)(Base + aByteOffset)) = value;
        }
    }
}
