using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.Memory;
using Cosmos.TestRunner.Framework;
using Sys = Cosmos.Kernel.System;
using TR = Cosmos.TestRunner.Framework.TestRunner;

namespace Cosmos.Kernel.Tests.Memory;

public unsafe class Kernel : Sys.Kernel
{
    /// <summary>Number of test cases registered with the TestRunner in BeforeRun.</summary>
    private const int ExpectedTestCount = 78;

    /// <summary>Expected argv length: argv[0] ("cosmos") plus the 3 args passed by limine.conf.</summary>
    private const int ExpectedArgvLength = 4;

    /// <summary>Hash code of boxed 'c': char.GetHashCode packs the char value into both 16-bit halves.</summary>
    private const int BoxedCharHashCode = 0x00630063;

    /// <summary>Length of the int array used by the allocation-and-access test.</summary>
    private const int AllocIntArrayLength = 100;

    /// <summary>Size of the large-allocation test buffer (1 MiB).</summary>
    private const int LargeAllocationSizeBytes = 1024 * 1024;

    /// <summary>Marker byte (0b1010_1010) written to the first byte of the large allocation.</summary>
    private const byte LargeAllocFirstMarker = 0xAA;

    /// <summary>Marker byte (0b0101_0101) written to the last byte of the large allocation.</summary>
    private const byte LargeAllocLastMarker = 0x55;

    /// <summary>MemCopy test length below the 16-byte SIMD threshold.</summary>
    private const int CopyLength8Bytes = 8;

    /// <summary>MemCopy test length at the SIMD threshold (smallest SIMD-enabled copy).</summary>
    private const int CopyLength16Bytes = 16;

    /// <summary>MemCopy test length: one 16-byte SIMD block plus an 8-byte tail.</summary>
    private const int CopyLength24Bytes = 24;

    /// <summary>MemCopy test length: two 16-byte SIMD blocks.</summary>
    private const int CopyLength32Bytes = 32;

    /// <summary>MemCopy test length: three 16-byte SIMD blocks.</summary>
    private const int CopyLength48Bytes = 48;

    /// <summary>Test length of four 16-byte SIMD blocks; also used by the MemSet and byte[] Array.Copy tests.</summary>
    private const int CopyLength64Bytes = 64;

    /// <summary>MemCopy test length: five 16-byte SIMD blocks.</summary>
    private const int CopyLength80Bytes = 80;

    /// <summary>MemCopy test length: eight 16-byte SIMD blocks.</summary>
    private const int CopyLength128Bytes = 128;

    /// <summary>Large SIMD test length; also used by the large byte[] Array.Copy test.</summary>
    private const int CopyLength256Bytes = 256;

    /// <summary>Large SIMD test length with an 8-byte unaligned tail.</summary>
    private const int CopyLength264Bytes = 264;

    /// <summary>MemCmp test length: one 8-byte block plus a 5-byte tail.</summary>
    private const int CompareLength13Bytes = 13;

    /// <summary>Index of the byte the MemCmp tail test changes: the last one, past every whole 4- and 8-byte word.</summary>
    private const int CompareTailIndex = 12;

    /// <summary>Index of the first differing byte in the MemCmp sign test, inside the 8-byte block.</summary>
    private const int CompareFirstDiffIndex = 2;

    /// <summary>Mask that truncates an index to a byte value when building fill patterns.</summary>
    private const int ByteValueMask = 0xFF;

    /// <summary>Fill value for the MemSet test.</summary>
    private const byte MemSetFillValue = 0xAB;

    /// <summary>Buffer length for the overlapping MemMove tests.</summary>
    private const int OverlapBufferLength = 32;

    /// <summary>Number of bytes moved in the overlapping MemMove tests.</summary>
    private const int OverlapMoveLength = 16;

    /// <summary>Byte distance between source and destination in the overlapping MemMove tests.</summary>
    private const int OverlapOffset = 8;

    /// <summary>Sentinel written to source buffers to prove data was (or was not) copied.</summary>
    private const byte SourceSentinel = 0xAA;

    /// <summary>Sentinel pre-loaded into destination buffers to detect unexpected writes.</summary>
    private const byte DestSentinel = 0xBB;

    /// <summary>Below-HHDM probe address that VirtualToPhysical must pass through unchanged.</summary>
    private const ulong PhysicalProbeAddress = 0x1000;

    /// <summary>Base of the top-2GiB kernel image window where NativeAOT places code and statics.</summary>
    private const ulong KernelImageWindowBase = 0xFFFF_FFFF_8000_0000;

    protected override void BeforeRun()
    {
        TR.Start("Memory Tests", expectedTests: ExpectedTestCount);

        // Boxing/Unboxing Tests
        TR.Run("Boxing_Char", TestBoxingChar);
        TR.Run("Boxing_Int32", TestBoxingInt32);
        TR.Run("Boxing_Byte", TestBoxingByte);
        TR.Run("Boxing_Long", TestBoxingLong);
        TR.Run("Boxing_Nullable", TestBoxingNullable);
        TR.Run("Boxing_Interface", TestBoxingInterface);
        TR.Run("Boxing_CustomStruct", TestBoxingCustomStruct);
        TR.Run("Boxing_ArrayCopy", TestArrayCopyWithBoxing);
        TR.Run("Boxing_Enum", TestBoxingEnum);
        TR.Run("Boxing_ValueTuple", TestBoxingValueTuple);
        TR.Run("Boxing_NullInterface", TestBoxingNullInterface);

        // Struct equality: ValueType.Equals/GetHashCode, byte-wise or field by
        // field through the ILC-injected __GetFieldHelper and RhBoxAny (#3362)
        TR.Run("StructEquals_BitwiseFields", TestStructEqualsBitwiseFields);
        TR.Run("StructEquals_RecordStructReferenceField", TestRecordStructEqualsReferenceField);
        TR.Run("StructEquals_ReferenceField", TestStructEqualsReferenceField);

        // Memory Allocation Tests
        TR.Run("Memory_CharArray", TestCharArrayAllocation);
        TR.Run("Memory_StringAllocation", TestStringAllocation);
        TR.Run("Memory_IntArray", TestIntArrayAllocation);
        TR.Run("Memory_StringConcat", TestStringConcatenation);
        TR.Run("Memory_StringBuilder", TestStringBuilder);
        TR.Run("Memory_ZeroLengthArray", TestZeroLengthArray);
        TR.Run("Memory_EmptyString", TestEmptyString);
        TR.Run("Memory_LargeAllocation", TestLargeAllocation);

        // Generic Collection Tests
        TR.Run("Collections_ListInt", TestListInt);
        TR.Run("Collections_ListString", TestListString);
        TR.Run("Collections_ListByte", TestListByte);
        TR.Run("Collections_ListLong", TestListLong);
        TR.Run("Collections_ListStruct", TestListStruct);
        TR.Run("Collections_ListContains", TestListContains);
        TR.Run("Collections_ListIndexOf", TestListIndexOf);
        TR.Run("Collections_ListRemoveAt", TestListRemoveAt);
        TR.Run("Collections_ListInsert", TestListInsert);
        TR.Run("Collections_ListRemove", TestListRemove);
        TR.Run("Collections_ListClear", TestListClear);
        TR.Run("Collections_ListToArray", TestListToArray);
        TR.Run("Collections_ListForeach", TestListForeach);
        TR.Run("Collections_ListEmpty", TestListEmpty);

        // Dictionary
        TR.Run("Collections_DictCustomComparer", TestDictionaryCustomComparer);
        TR.Run("Collections_DictAddGet", TestDictionaryAddGet);
        TR.Run("Collections_DictIndexer", TestDictionaryIndexer);
        TR.Run("Collections_DictContains", TestDictionaryContains);
        TR.Run("Collections_DictRemove", TestDictionaryRemove);
        TR.Run("Collections_DictClear", TestDictionaryClear);
        TR.Run("Collections_DictTryGetValue", TestDictionaryTryGetValue);
        TR.Run("Collections_DictKeysValues", TestDictionaryKeysValues);
        TR.Run("Collections_DictEmpty", TestDictionaryEmpty);

        // IEnumerable
        TR.Run("Collections_IEnumerable", TestIEnumerable);

        // Memory Copy Tests (SIMD enabled for 16+ bytes)
        TR.Run("MemCopy_8Bytes", TestMemCopy8Bytes);
        TR.Run("MemCopy_16Bytes", TestMemCopy16Bytes);
        TR.Run("MemCopy_24Bytes", TestMemCopy24Bytes);
        TR.Run("MemCopy_32Bytes", TestMemCopy32Bytes);
        TR.Run("MemCopy_48Bytes", TestMemCopy48Bytes);
        TR.Run("MemCopy_64Bytes", TestMemCopy64Bytes);
        TR.Run("MemCopy_80Bytes", TestMemCopy80Bytes);
        TR.Run("MemCopy_128Bytes", TestMemCopy128Bytes);
        TR.Run("MemCopy_256Bytes", TestMemCopy256Bytes);
        TR.Run("MemCopy_264Bytes", TestMemCopy264Bytes);
        TR.Run("MemSet_64Bytes", TestMemSet64Bytes);
        TR.Run("MemMove_Overlap", TestMemMoveOverlap);
        TR.Run("MemCopy_0Bytes", TestMemCopy0Bytes);
        TR.Run("MemCopy_1Byte", TestMemCopy1Byte);
        TR.Run("MemMove_Overlap_DestBeforeSrc", TestMemMoveOverlapDestBeforeSrc);
        TR.Run("MemCmp_EqualBuffers", TestMemCmpEqualBuffers);
        TR.Run("MemCmp_DifferenceInTail", TestMemCmpDifferenceInTail);
        TR.Run("MemCmp_SignFollowsFirstUnsignedByte", TestMemCmpSignFollowsFirstUnsignedByte);

        // Per-thread allocation accounting (TLAB)
        TR.Run("Memory_ThreadAllocBytesPositive", TestThreadAllocBytesPositive);
        TR.Run("Memory_TotalAllocBytesPositive", TestTotalAllocBytesPositive);

        // Cmdline parsing — limine.conf passes "arg1 arg2 arg3"
        TR.Run("Cmdline_ArgCount", TestCmdlineArgCount);
        TR.Run("Cmdline_Argv0IsCosmos", TestCmdlineArgv0);
        TR.Run("Cmdline_ArgValues", TestCmdlineArgValues);

        // Array.Copy Tests (uses SIMD via memmove/RhBulkMoveWithWriteBarrier)
        TR.Run("ArrayCopy_IntArray", TestArrayCopyIntArray);
        TR.Run("ArrayCopy_ByteArray", TestArrayCopyByteArray);
        TR.Run("ArrayCopy_LargeArray", TestArrayCopyLargeArray);
        TR.Run("ArrayCopy_ZeroLength", TestArrayCopyZeroLength);
        TR.Run("ArrayCopy_Overlap", TestArrayCopyOverlap);

        // VirtualToPhysical — the DMA-address translation every storage/GIC
        // buffer goes through. Pins the two valid classes and the loud
        // rejection of the invalid one.
        TR.Run("V2P_HhdmAlias_Translates", TestV2PHhdmAliasTranslates);
        TR.Run("V2P_PhysicalValue_PassesThrough", TestV2PPhysicalPassesThrough);
        TR.Run("V2P_KernelImageAddress_Rejected", TestV2PKernelImageRejected);

        // The per-type page counts the live-debug snapshot reads from the timer tick.
        TR.Run("PageAllocator_PageCounts_MatchTheRat", TestPageCountsMatchTheRat);

        TR.Finish();
    }

    protected override void Run()
    {
        // All tests ran in BeforeRun; stop the main loop after one iteration
        Stop();
    }

    protected override void AfterRun()
    {
        // Flush coverage data and signal QEMU to terminate
        TR.Complete();
        Cosmos.Kernel.System.Power.Halt();
    }

    // ==================== Boxing/Unboxing Tests ====================

    private static void TestBoxingChar()
    {
        object boxed = 'c';
        Assert.Equal("c", boxed.ToString());
        Assert.Equal(BoxedCharHashCode, boxed.GetHashCode());

        char unboxed = (char)boxed;
        Assert.True(unboxed == 'c', "Boxing: char to object and back");
    }

    private static void TestBoxingInt32()
    {
        object boxed = 42;
        Assert.Equal("42", boxed.ToString());
        Assert.Equal(42, boxed.GetHashCode());
        Assert.True(boxed.Equals(42), "Int32.Equals on boxed int (same value)");
        Assert.True(!boxed.Equals(5), "Int32.Equals on boxed int (different value)");

        object boxed2 = 42;
        Assert.True(Object.Equals(boxed, boxed2), "Object.Equals with two boxed ints");

        int unboxed = (int)boxed;
        Assert.True(unboxed == 42, "Boxing: int to object and back");
    }

    private static void TestBoxingByte()
    {
        byte value = 255;
        object boxed = value;
        byte unboxed = (byte)boxed;
        Assert.True(unboxed == 255, "Boxing: byte to object and back");
    }

    private static void TestBoxingLong()
    {
        long value = 9876543210L;
        object boxed = value;
        long unboxed = (long)boxed;
        Assert.True(unboxed == 9876543210L, "Boxing: long to object and back");
    }

    private static void TestBoxingNullable()
    {
        // Test null case
        int? nullableNull = null;
        object boxedNull = nullableNull;
        Assert.True(boxedNull == null, "Boxing: Nullable<int> null boxes to null");

        // Test value case
        int? nullableValue = 777;
        object boxedValue = nullableValue;
        Assert.True(boxedValue != null && (int)boxedValue == 777, "Boxing: Nullable<int> with value boxes correctly");
    }

    private static void TestBoxingInterface()
    {
        int value = 100;
        IComparable comparable = value;
        Assert.True(comparable != null, "Boxing: int to interface (IComparable)");
    }

    private static void TestBoxingCustomStruct()
    {
        TestPoint point = new TestPoint { X = 10, Y = 20 };
        object boxed = point;
        TestPoint unboxed = (TestPoint)boxed;
        Assert.True(unboxed.X == 10 && unboxed.Y == 20, "Boxing: custom struct box/unbox");
    }

    private static void TestArrayCopyWithBoxing()
    {
        int[] sourceIntArray = new int[] { 10, 20, 30 };
        object[] destObjectArray = new object[3];

        Array.Copy(sourceIntArray, destObjectArray, 3);

        bool passed = (int)destObjectArray[0] == 10 &&
                     (int)destObjectArray[1] == 20 &&
                     (int)destObjectArray[2] == 30;
        Assert.True(passed, "Boxing: Array.Copy with automatic boxing");
    }

    private static void TestBoxingEnum()
    {
        TestEnum val = TestEnum.ValueB;
        object boxed = val;
        Assert.True(boxed is TestEnum, "Boxing: enum is TestEnum");
        Assert.True((TestEnum)boxed == TestEnum.ValueB, "Boxing: enum value preserved");
    }

    private static void TestBoxingValueTuple()
    {
        var tuple = (1, "test");
        object boxed = tuple;
        var unboxed = ((int, string))boxed;
        Assert.True(unboxed.Item1 == 1 && unboxed.Item2 == "test", "Boxing: ValueTuple box/unbox");
    }

    private static void TestBoxingNullInterface()
    {
        IComparable comparable = null;
        object boxed = comparable;
        Assert.True(boxed == null, "Boxing: null interface is null object");
    }

    // ==================== Struct Equality Tests ====================
    // ValueType.Equals compares a struct without GC references byte by byte.
    // A struct with a reference field gets an ILC-injected __GetFieldHelper
    // override and is compared field by field: CoreLib boxes each field
    // through RhBoxAny, which for a reference-typed field must return the
    // reference stored in the field, not the field's address (CosmosOS/Cosmos#3362).

    private static void TestStructEqualsBitwiseFields()
    {
        TestPoint a = new TestPoint { X = 10, Y = 20 };
        TestPoint same = new TestPoint { X = 10, Y = 20 };
        TestPoint other = new TestPoint { X = 10, Y = 21 };

        Assert.True(a.Equals(same), "StructEquals: bitwise struct equals the same values");
        Assert.False(a.Equals(other), "StructEquals: bitwise struct differs on one field");
        Assert.False(a.Equals(null), "StructEquals: bitwise struct never equals null");
        Assert.True(a.GetHashCode() == same.GetHashCode(), "StructEquals: bitwise struct hash codes agree");
        Assert.True(EqualityComparer<TestPoint>.Default.Equals(a, same), "StructEquals: EqualityComparer<T>.Default on a bitwise struct");
    }

    private static void TestRecordStructEqualsReferenceField()
    {
        // A record struct implements IEquatable<T> itself and compares its
        // fields through EqualityComparer<TField>.Default, never through
        // ValueType.Equals: it works whatever RhBoxAny does.
        TestTaggedRecord a = new TestTaggedRecord(20, new string('t', 3));
        TestTaggedRecord same = new TestTaggedRecord(20, "ttt");
        TestTaggedRecord otherTag = new TestTaggedRecord(20, "other");

        Assert.True(a.Equals(same), "StructEquals: record struct equals the same values");
        Assert.True(a == same, "StructEquals: record struct == on the same values");
        Assert.True(a != otherTag, "StructEquals: record struct != on another tag");
        Assert.True(a.Equals((object)same), "StructEquals: record struct Equals(object)");
        Assert.False(a.Equals(default(TestTaggedRecord)), "StructEquals: record struct vs default");
        Assert.True(EqualityComparer<TestTaggedRecord>.Default.Equals(a, same), "StructEquals: EqualityComparer<T>.Default on a record struct");
        Assert.True(a.GetHashCode() == same.GetHashCode(), "StructEquals: record struct hash codes agree");
    }

    private static void TestStructEqualsReferenceField()
    {
        // The issue's shape: a plain struct with an int and a string, compared
        // with the inherited ValueType.Equals. The string of `same` is built at
        // run time so the two fields hold distinct objects with equal contents.
        TestTaggedValue a = new TestTaggedValue { Value = 20, Tag = "ttt" };
        TestTaggedValue same = new TestTaggedValue { Value = 20, Tag = new string('t', 3) };
        TestTaggedValue otherTag = new TestTaggedValue { Value = 20, Tag = "other" };
        TestTaggedValue otherValue = new TestTaggedValue { Value = 21, Tag = "ttt" };
        TestTaggedValue untagged = new TestTaggedValue { Value = 20, Tag = null };

        Assert.True(a.Equals(same), "StructEquals: reference field struct equals the same values");
        Assert.False(a.Equals(otherTag), "StructEquals: reference field struct differs on the string");
        Assert.False(a.Equals(otherValue), "StructEquals: reference field struct differs on the int");
        Assert.False(a.Equals(untagged), "StructEquals: reference field struct vs a null field");
        Assert.False(untagged.Equals(a), "StructEquals: null field vs a reference field struct");
        Assert.True(untagged.Equals(new TestTaggedValue { Value = 20 }), "StructEquals: two null fields are equal");
        Assert.False(a.Equals(default(TestTaggedValue)), "StructEquals: reference field struct vs default");
        Assert.True(Equals(a, same), "StructEquals: object.Equals(a, b) on a reference field struct");
        Assert.False(EqualityComparer<TestTaggedValue>.Default.Equals(a, default), "StructEquals: EqualityComparer<T>.Default vs default");
        Assert.True(EqualityComparer<TestTaggedValue>.Default.Equals(a, same), "StructEquals: EqualityComparer<T>.Default on the same values");
        Assert.True(a.GetHashCode() == same.GetHashCode(), "StructEquals: reference field struct hash codes agree");
    }

    // ==================== Memory Allocation Tests ====================

    private static void TestCharArrayAllocation()
    {
        char[] testChars = new char[] { 'R', 'h', 'p' };
        Assert.True(testChars.Length == 3 && testChars[0] == 'R', "Memory: char array allocation");
    }

    private static void TestStringAllocation()
    {
        char[] chars = new char[] { 'R', 'h', 'p' };
        string str = new string(chars);
        Assert.True(str == "Rhp", "Memory: string allocation from char array");
    }

    private static void TestIntArrayAllocation()
    {
        int[] array = new int[AllocIntArrayLength];
        for (int i = 0; i < 10; i++)
        {
            array[i] = i * 10;
        }
        Assert.True(array[0] == 0 && array[1] == 10 && array[2] == 20, "Memory: int array allocation and access");
    }

    private static void TestStringConcatenation()
    {
        string str1 = "Hello";
        string str2 = "World";
        string str3 = str1 + " " + str2;
        Assert.True(str3 == "Hello World", "Memory: string concatenation");
    }

    private static void TestStringBuilder()
    {
        StringBuilder sb = new StringBuilder();
        sb.Append("Hello");
        sb.Append(" ");
        sb.Append("StringBuilder");
        string result = sb.ToString();
        Assert.True(result == "Hello StringBuilder", "Memory: StringBuilder operations");
    }

    private static void TestZeroLengthArray()
    {
        int[] arr = new int[0];
        Assert.True(arr != null && arr.Length == 0, "Memory: zero-length array allocation");
    }

    private static void TestEmptyString()
    {
        string s = string.Empty;
        Assert.True(s != null && s.Length == 0, "Memory: empty string access");
    }

    private static void TestLargeAllocation()
    {
        int size = LargeAllocationSizeBytes;
        byte[] large = new byte[size];
        large[0] = LargeAllocFirstMarker;
        large[size - 1] = LargeAllocLastMarker;
        Assert.True(large.Length == size && large[0] == LargeAllocFirstMarker && large[size - 1] == LargeAllocLastMarker, "Memory: 1MB allocation");
    }

    // ==================== Generic Collection Tests ====================

    private static void TestListInt()
    {
        List<int> list = new List<int>();
        list.Add(100);
        list.Add(200);
        list.Add(300);
        Assert.True(list.Count == 3 && list[0] == 100 && list[1] == 200 && list[2] == 300, "Collections: List<int> Add and indexer");
    }

    private static void TestListString()
    {
        List<string> list = new List<string>();
        list.Add("First");
        list.Add("Second");
        list.Add("Third");
        list.Add("Fourth");
        list.Add("Fifth");

        Assert.True(list.Count == 5 && list[0] == "First" && list[4] == "Fifth", "Collections: List<string> with resize");
    }

    private static void TestListByte()
    {
        List<byte> list = new List<byte>();
        list.Add(0xFF);
        list.Add(0x00);
        list.Add(0xAB);
        list.Add(0x12);

        Assert.True(list.Count == 4 && list[0] == 0xFF && list[2] == 0xAB, "Collections: List<byte> operations");
    }

    private static void TestListLong()
    {
        List<long> list = new List<long>();
        list.Add(0x123456789ABCDEF0);
        list.Add(-9999999999999);
        list.Add(42);

        Assert.True(list.Count == 3 && list[0] == 0x123456789ABCDEF0 && list[2] == 42, "Collections: List<long> with 64-bit values");
    }

    private static void TestListStruct()
    {
        List<TestPoint> list = new List<TestPoint>();
        list.Add(new TestPoint { X = 1, Y = 2 });
        list.Add(new TestPoint { X = 3, Y = 4 });
        list.Add(new TestPoint { X = 5, Y = 6 });

        Assert.True(list.Count == 3 && list[0].X == 1 && list[2].Y == 6, "Collections: List<struct> operations");
    }

    private static void TestListContains()
    {
        List<int> list = new List<int>();
        list.Add(10);
        list.Add(20);
        list.Add(30);

        bool found20 = list.Contains(20);
        bool found99 = list.Contains(99);

        Assert.True(found20 && !found99, "Collections: List.Contains method");
    }

    private static void TestListIndexOf()
    {
        List<int> list = new List<int>();
        list.Add(10);
        list.Add(20);
        list.Add(30);

        int index20 = list.IndexOf(20);
        int index99 = list.IndexOf(99);

        Assert.True(index20 == 1 && index99 == -1, "Collections: List.IndexOf method");
    }

    private static void TestListRemoveAt()
    {
        List<int> list = new List<int>();
        list.Add(10);
        list.Add(20);
        list.Add(30);
        list.Add(40);
        list.Add(50);

        int idx = list.IndexOf(30);
        list.RemoveAt(idx);

        Assert.True(list.Count == 4 && list[2] == 40, "Collections: List.RemoveAt method");
    }

    private static void TestDictionaryAddGet()
    {
        Dictionary<int, string> dict = new Dictionary<int, string>();
        dict.Add(1, "One");
        dict.Add(2, "Two");

        Assert.True(dict.Count == 2, "Dictionary.Add count");
        Assert.True(dict[1] == "One" && dict[2] == "Two", "Dictionary.Add get values");
    }

    private static void TestListInsert()
    {
        List<int> list = new List<int>();
        list.Add(1);
        list.Add(3);
        list.Insert(1, 2);

        Assert.True(list.Count == 3 && list[1] == 2 && list[2] == 3, "List.Insert");
    }

    private static void TestListRemove()
    {
        List<string> list = new List<string>();
        list.Add("A");
        list.Add("B");
        list.Add("A");

        bool removed = list.Remove("A"); // Removes first "A"
        Assert.True(removed && list.Count == 2 && list[0] == "B" && list[1] == "A", "List.Remove");
    }

    private static void TestListClear()
    {
        List<int> list = new List<int>();
        list.Add(1);
        list.Clear();
        Assert.True(list.Count == 0, "List.Clear");
    }

    private static void TestListToArray()
    {
        List<int> list = new List<int>();
        list.Add(1);
        list.Add(2);
        int[] arr = list.ToArray();

        Assert.True(arr.Length == 2 && arr[0] == 1 && arr[1] == 2, "List.ToArray");
    }

    private static void TestListForeach()
    {
        List<int> list = new List<int>();
        list.Add(1);
        list.Add(2);
        list.Add(3);

        int sum = 0;
        foreach (int i in list)
        {
            sum += i;
        }

        Assert.True(sum == 6, "List foreach iteration");
    }

    private static void TestListEmpty()
    {
        List<int> list = new List<int>();
        Assert.True(list.Count == 0, "Collections: empty list count");
        Assert.True(!list.Contains(1), "Collections: empty list contains");
        Assert.True(list.ToArray().Length == 0, "Collections: empty list ToArray");
    }

    // ==================== Dictionary Tests ====================

    private static void TestDictionaryIndexer()
    {
        Dictionary<string, int> dict = new Dictionary<string, int>();

        string keyA = "KeyA";
        string keyB = "KeyB";
        string keyC = "KeyC";

        // 1. Test Add and Get with string keys
        dict.Add(keyA, 10);
        dict.Add(keyB, 20);
        Assert.True(dict[keyA] == 10 && dict[keyB] == 20, "Dictionary string key Add/Get");

        // 2. Test Update via Indexer
        dict[keyA] = 30;
        Assert.True(dict[keyA] == 30, "Dictionary string key Update");

        // 3. Test Insert via Indexer
        dict[keyC] = 40;
        Assert.True(dict[keyC] == 40, "Dictionary string key Insert via Indexer");
    }

    private static void TestDictionaryCustomComparer()
    {
        Dictionary<string, int> dict = new Dictionary<string, int>(new SimpleStringComparer());
        dict.Add("KeyA", 1);
        dict.Add("KeyB", 2);
        Assert.True(dict["KeyA"] == 1 && dict["KeyB"] == 2, "Dictionary with custom comparer");
    }

    private static void TestDictionaryContains()
    {
        Dictionary<int, string> dict = new Dictionary<int, string>();
        dict.Add(1, "One");

        Assert.True(dict.ContainsKey(1), "Dictionary.ContainsKey found");
        Assert.True(!dict.ContainsKey(2), "Dictionary.ContainsKey not found");
        Assert.True(dict.ContainsValue("One"), "Dictionary.ContainsValue found");
        Assert.True(!dict.ContainsValue("Two"), "Dictionary.ContainsValue not found");
    }

    private static void TestDictionaryRemove()
    {
        Dictionary<int, string> dict = new Dictionary<int, string>();
        dict.Add(1, "One");
        dict.Add(2, "Two");

        bool removed = dict.Remove(1);
        Assert.True(removed && dict.Count == 1 && !dict.ContainsKey(1), "Dictionary.Remove existing");

        bool removed2 = dict.Remove(3);
        Assert.True(!removed2 && dict.Count == 1, "Dictionary.Remove non-existing");
    }

    private static void TestDictionaryClear()
    {
        Dictionary<int, string> dict = new Dictionary<int, string>();
        dict.Add(1, "One");
        dict.Add(2, "Two");

        dict.Clear();
        Assert.True(dict.Count == 0 && !dict.ContainsKey(1), "Dictionary.Clear");
    }

    private static void TestDictionaryTryGetValue()
    {
        Dictionary<int, string> dict = new Dictionary<int, string>();
        dict.Add(1, "One");

        string val;
        bool found = dict.TryGetValue(1, out val);
        Assert.True(found && val == "One", "Dictionary.TryGetValue found");

        bool found2 = dict.TryGetValue(2, out val);
        Assert.True(!found2 && val == null, "Dictionary.TryGetValue not found");
    }

    private static void TestDictionaryKeysValues()
    {
        Dictionary<int, string> dict = new Dictionary<int, string>();
        dict.Add(1, "One");
        dict.Add(2, "Two");

        int keySum = 0;
        foreach (var k in dict.Keys)
        {
            keySum += k;
        }

        Assert.True(keySum == 3, "Dictionary.Keys iteration");

        Assert.True(dict.Values != null && dict.Values.Count == 2, "Dictionary.Values access");
    }

    private static void TestDictionaryEmpty()
    {
        Dictionary<int, int> dict = new Dictionary<int, int>();
        Assert.True(dict.Count == 0, "Dictionary: empty count");
        Assert.True(!dict.ContainsKey(1), "Dictionary: empty ContainsKey");
        int val;
        Assert.True(!dict.TryGetValue(1, out val), "Dictionary: empty TryGetValue");
    }

    // ==================== IEnumerable Tests ====================

    private static void TestIEnumerable()
    {
        int[] arr = new int[] { 1, 2, 3 };
        IEnumerable<int> enumerable = arr;

        int sum = 0;
        foreach (int i in enumerable)
        {
            sum += i;
        }

        Assert.True(sum == 6, "IEnumerable foreach on array");
    }

    // ==================== Per-Thread Allocation Tests ====================

    private static void TestThreadAllocBytesPositive()
    {
        // GC.GetAllocatedBytesForCurrentThread() tracks per-thread TLAB allocations.
        // After all the previous allocation tests, it must be > 0.
        long threadBytes = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(threadBytes > 0, "Memory: per-thread allocated bytes must be > 0, got: " + threadBytes);
    }

    private static void TestTotalAllocBytesPositive()
    {
        // GC.GetTotalAllocatedBytes() must be > 0 after allocations
        long total = GC.GetTotalAllocatedBytes(precise: false);
        Assert.True(total > 0, "Memory: total allocated bytes must be > 0");
    }

    // ==================== Memory Copy Tests ====================

    private static void TestMemCopy8Bytes()
    {
        byte* src = stackalloc byte[CopyLength8Bytes];
        byte* dest = stackalloc byte[CopyLength8Bytes];

        for (int i = 0; i < CopyLength8Bytes; i++)
        {
            src[i] = (byte)(i + 1);
        }

        for (int i = 0; i < CopyLength8Bytes; i++)
        {
            dest[i] = 0;
        }

        MemoryOp.MemCopy(dest, src, CopyLength8Bytes);

        bool passed = true;
        for (int i = 0; i < CopyLength8Bytes; i++)
        {
            if (dest[i] != (byte)(i + 1))
            {
                passed = false;
            }
        }
        Assert.True(passed, "MemCopy: 8-byte copy");
    }

    private static void TestMemCopy16Bytes()
    {
        byte* src = stackalloc byte[CopyLength16Bytes];
        byte* dest = stackalloc byte[CopyLength16Bytes];

        for (int i = 0; i < CopyLength16Bytes; i++)
        {
            src[i] = (byte)(i + 1);
        }

        for (int i = 0; i < CopyLength16Bytes; i++)
        {
            dest[i] = 0;
        }

        MemoryOp.MemCopy(dest, src, CopyLength16Bytes);

        bool passed = true;
        for (int i = 0; i < CopyLength16Bytes; i++)
        {
            if (dest[i] != (byte)(i + 1))
            {
                passed = false;
            }
        }
        Assert.True(passed, "MemCopy: 16-byte copy");
    }

    private static void TestMemCopy24Bytes()
    {
        byte* src = stackalloc byte[CopyLength24Bytes];
        byte* dest = stackalloc byte[CopyLength24Bytes];

        for (int i = 0; i < CopyLength24Bytes; i++)
        {
            src[i] = (byte)(i + 1);
        }

        for (int i = 0; i < CopyLength24Bytes; i++)
        {
            dest[i] = 0;
        }

        MemoryOp.MemCopy(dest, src, CopyLength24Bytes);

        bool passed = true;
        for (int i = 0; i < CopyLength24Bytes; i++)
        {
            if (dest[i] != (byte)(i + 1))
            {
                passed = false;
            }
        }
        Assert.True(passed, "MemCopy: 24-byte copy");
    }

    private static void TestMemCopy32Bytes()
    {
        byte* src = stackalloc byte[CopyLength32Bytes];
        byte* dest = stackalloc byte[CopyLength32Bytes];

        for (int i = 0; i < CopyLength32Bytes; i++)
        {
            src[i] = (byte)(i + 1);
        }

        for (int i = 0; i < CopyLength32Bytes; i++)
        {
            dest[i] = 0;
        }

        MemoryOp.MemCopy(dest, src, CopyLength32Bytes);

        bool passed = true;
        for (int i = 0; i < CopyLength32Bytes; i++)
        {
            if (dest[i] != (byte)(i + 1))
            {
                passed = false;
            }
        }
        Assert.True(passed, "MemCopy: 32-byte copy");
    }

    private static void TestMemCopy48Bytes()
    {
        byte* src = stackalloc byte[CopyLength48Bytes];
        byte* dest = stackalloc byte[CopyLength48Bytes];

        for (int i = 0; i < CopyLength48Bytes; i++)
        {
            src[i] = (byte)((i + 1) & ByteValueMask);
        }

        for (int i = 0; i < CopyLength48Bytes; i++)
        {
            dest[i] = 0;
        }

        MemoryOp.MemCopy(dest, src, CopyLength48Bytes);

        bool passed = true;
        for (int i = 0; i < CopyLength48Bytes; i++)
        {
            if (dest[i] != (byte)((i + 1) & ByteValueMask))
            {
                passed = false;
            }
        }
        Assert.True(passed, "MemCopy: 48-byte copy");
    }

    private static void TestMemCopy64Bytes()
    {
        byte* src = stackalloc byte[CopyLength64Bytes];
        byte* dest = stackalloc byte[CopyLength64Bytes];

        for (int i = 0; i < CopyLength64Bytes; i++)
        {
            src[i] = (byte)((i + 1) & ByteValueMask);
        }

        for (int i = 0; i < CopyLength64Bytes; i++)
        {
            dest[i] = 0;
        }

        MemoryOp.MemCopy(dest, src, CopyLength64Bytes);

        bool passed = true;
        for (int i = 0; i < CopyLength64Bytes; i++)
        {
            if (dest[i] != (byte)((i + 1) & ByteValueMask))
            {
                passed = false;
            }
        }
        Assert.True(passed, "MemCopy: 64-byte copy");
    }

    private static void TestMemCopy80Bytes()
    {
        byte* src = stackalloc byte[CopyLength80Bytes];
        byte* dest = stackalloc byte[CopyLength80Bytes];

        for (int i = 0; i < CopyLength80Bytes; i++)
        {
            src[i] = (byte)((i + 1) & ByteValueMask);
        }

        for (int i = 0; i < CopyLength80Bytes; i++)
        {
            dest[i] = 0;
        }

        MemoryOp.MemCopy(dest, src, CopyLength80Bytes);

        bool passed = true;
        for (int i = 0; i < CopyLength80Bytes; i++)
        {
            if (dest[i] != (byte)((i + 1) & ByteValueMask))
            {
                passed = false;
            }
        }
        Assert.True(passed, "MemCopy: 80-byte copy");
    }

    private static void TestMemCopy128Bytes()
    {
        byte* src = stackalloc byte[CopyLength128Bytes];
        byte* dest = stackalloc byte[CopyLength128Bytes];

        for (int i = 0; i < CopyLength128Bytes; i++)
        {
            src[i] = (byte)((i + 1) & ByteValueMask);
        }

        for (int i = 0; i < CopyLength128Bytes; i++)
        {
            dest[i] = 0;
        }

        MemoryOp.MemCopy(dest, src, CopyLength128Bytes);

        bool passed = true;
        for (int i = 0; i < CopyLength128Bytes; i++)
        {
            if (dest[i] != (byte)((i + 1) & ByteValueMask))
            {
                passed = false;
            }
        }
        Assert.True(passed, "MemCopy: 128-byte copy");
    }

    private static void TestMemCopy256Bytes()
    {
        byte* src = stackalloc byte[CopyLength256Bytes];
        byte* dest = stackalloc byte[CopyLength256Bytes];

        for (int i = 0; i < CopyLength256Bytes; i++)
        {
            src[i] = (byte)(i & ByteValueMask);
        }

        for (int i = 0; i < CopyLength256Bytes; i++)
        {
            dest[i] = 0;
        }

        MemoryOp.MemCopy(dest, src, CopyLength256Bytes);

        bool passed = true;
        for (int i = 0; i < CopyLength256Bytes; i++)
        {
            if (dest[i] != (byte)(i & ByteValueMask))
            {
                passed = false;
            }
        }
        Assert.True(passed, "MemCopy: 256-byte copy");
    }

    private static void TestMemCopy264Bytes()
    {
        byte* src = stackalloc byte[CopyLength264Bytes];
        byte* dest = stackalloc byte[CopyLength264Bytes];

        for (int i = 0; i < CopyLength264Bytes; i++)
        {
            src[i] = (byte)(i & ByteValueMask);
        }

        for (int i = 0; i < CopyLength264Bytes; i++)
        {
            dest[i] = 0;
        }

        MemoryOp.MemCopy(dest, src, CopyLength264Bytes);

        bool passed = true;
        for (int i = 0; i < CopyLength264Bytes; i++)
        {
            if (dest[i] != (byte)(i & ByteValueMask))
            {
                passed = false;
            }
        }
        Assert.True(passed, "MemCopy: 264-byte copy");
    }

    private static void TestMemSet64Bytes()
    {
        byte* dest = stackalloc byte[CopyLength64Bytes];

        // Clear first
        for (int i = 0; i < CopyLength64Bytes; i++)
        {
            dest[i] = 0;
        }

        // Fill with value 0xAB
        MemoryOp.MemSet(dest, MemSetFillValue, CopyLength64Bytes);

        bool passed = true;
        for (int i = 0; i < CopyLength64Bytes; i++)
        {
            if (dest[i] != MemSetFillValue)
            {
                passed = false;
            }
        }
        Assert.True(passed, "MemSet: 64 bytes with 0xAB");
    }

    private static void TestMemMoveOverlap()
    {
        // Test overlapping copy (dest > src)
        byte* buffer = stackalloc byte[OverlapBufferLength];

        for (int i = 0; i < OverlapMoveLength; i++)
        {
            buffer[i] = (byte)(i + 1);
        }

        for (int i = OverlapMoveLength; i < OverlapBufferLength; i++)
        {
            buffer[i] = 0;
        }

        // Move 16 bytes from offset 0 to offset 8 (overlapping)
        MemoryOp.MemMove(buffer + OverlapOffset, buffer, OverlapMoveLength);

        bool passed = true;
        // First 8 bytes should be unchanged
        for (int i = 0; i < OverlapOffset; i++)
        {
            if (buffer[i] != (byte)(i + 1))
            {
                passed = false;
            }
        }
        // Bytes 8-23 should be copies of original 0-15
        for (int i = OverlapOffset; i < OverlapOffset + OverlapMoveLength; i++)
        {
            if (buffer[i] != (byte)(i - OverlapOffset + 1))
            {
                passed = false;
            }
        }
        Assert.True(passed, "MemMove: overlapping regions");
    }

    private static void TestMemCopy0Bytes()
    {
        byte* src = stackalloc byte[1];
        byte* dest = stackalloc byte[1];
        src[0] = SourceSentinel;
        dest[0] = DestSentinel;
        MemoryOp.MemCopy(dest, src, 0);
        Assert.True(dest[0] == DestSentinel, "MemCopy: 0 bytes is no-op");
    }

    private static void TestMemCopy1Byte()
    {
        byte* src = stackalloc byte[1];
        byte* dest = stackalloc byte[1];
        src[0] = SourceSentinel;
        dest[0] = DestSentinel;
        MemoryOp.MemCopy(dest, src, 1);
        Assert.True(dest[0] == SourceSentinel, "MemCopy: 1 byte copy");
    }

    private static void TestMemMoveOverlapDestBeforeSrc()
    {
        byte* buffer = stackalloc byte[OverlapBufferLength];
        for (int i = 0; i < OverlapBufferLength; i++)
        {
            buffer[i] = (byte)i;
        }

        // Move 16 bytes from offset 8 to offset 0 (overlapping, dest < src)
        MemoryOp.MemMove(buffer, buffer + OverlapOffset, OverlapMoveLength);

        bool passed = true;
        for (int i = 0; i < OverlapMoveLength; i++)
        {
            if (buffer[i] != (byte)(i + OverlapOffset))
            {
                passed = false;
            }
        }
        Assert.True(passed, "MemMove: overlapping regions (dest < src)");
    }

    private static void FillComparePair(byte* a, byte* b)
    {
        for (int i = 0; i < CompareLength13Bytes; i++)
        {
            a[i] = (byte)(i + 1);
            b[i] = (byte)(i + 1);
        }
    }

    private static void TestMemCmpEqualBuffers()
    {
        byte* a = stackalloc byte[CompareLength13Bytes];
        byte* b = stackalloc byte[CompareLength13Bytes];
        FillComparePair(a, b);
        Assert.True(MemoryOp.MemCmp(a, b, CompareLength13Bytes) == 0, "MemCmp: equal buffers compare to 0");
        Assert.True(MemoryOp.MemCmp(a, b, 0) == 0, "MemCmp: 0 bytes compare to 0");
    }

    private static void TestMemCmpDifferenceInTail()
    {
        byte* a = stackalloc byte[CompareLength13Bytes];
        byte* b = stackalloc byte[CompareLength13Bytes];
        FillComparePair(a, b);
        b[CompareTailIndex]++;
        Assert.True(MemoryOp.MemCmp(a, b, CompareLength13Bytes) < 0, "MemCmp: a difference past the last 8-byte block counts");
        Assert.True(MemoryOp.MemCmp(a, b, CompareTailIndex) == 0, "MemCmp: bytes past count are ignored");
    }

    private static void TestMemCmpSignFollowsFirstUnsignedByte()
    {
        byte* a = stackalloc byte[CompareLength13Bytes];
        byte* b = stackalloc byte[CompareLength13Bytes];
        FillComparePair(a, b);

        // The first difference decides, even when a later byte differs the other way
        // (a numeric compare of little-endian words would let the later byte win).
        a[CompareFirstDiffIndex] = 0x80;
        b[CompareFirstDiffIndex] = 0x01;
        a[CompareFirstDiffIndex + 1] = 0x00;
        b[CompareFirstDiffIndex + 1] = 0xFF;
        Assert.True(MemoryOp.MemCmp(a, b, CompareLength13Bytes) > 0, "MemCmp: 0x80 sorts after 0x01 (unsigned bytes)");
        Assert.True(MemoryOp.MemCmp(b, a, CompareLength13Bytes) < 0, "MemCmp: swapping the operands flips the sign");
    }

    // ==================== Array.Copy Tests ====================

    private static void TestArrayCopyIntArray()
    {
        int[] source = new int[] { 1, 2, 3, 4, 5 };
        int[] dest = new int[5];

        Array.Copy(source, dest, 5);

        bool passed = dest[0] == 1 && dest[1] == 2 && dest[2] == 3 && dest[3] == 4 && dest[4] == 5;
        Assert.True(passed, "Array.Copy: int[] copy");
    }

    private static void TestArrayCopyByteArray()
    {
        byte[] source = new byte[CopyLength64Bytes];
        byte[] dest = new byte[CopyLength64Bytes];

        for (int i = 0; i < CopyLength64Bytes; i++)
        {
            source[i] = (byte)(i + 1);
        }

        Array.Copy(source, dest, CopyLength64Bytes);

        bool passed = true;
        for (int i = 0; i < CopyLength64Bytes; i++)
        {
            if (dest[i] != (byte)(i + 1))
            {
                passed = false;
            }
        }
        Assert.True(passed, "Array.Copy: byte[] 64 bytes");
    }

    private static void TestArrayCopyLargeArray()
    {
        byte[] source = new byte[CopyLength256Bytes];
        byte[] dest = new byte[CopyLength256Bytes];

        for (int i = 0; i < CopyLength256Bytes; i++)
        {
            source[i] = (byte)(i & ByteValueMask);
        }

        Array.Copy(source, dest, CopyLength256Bytes);

        bool passed = true;
        for (int i = 0; i < CopyLength256Bytes; i++)
        {
            if (dest[i] != (byte)(i & ByteValueMask))
            {
                passed = false;
            }
        }
        Assert.True(passed, "Array.Copy: byte[] 256 bytes (large SIMD)");
    }

    private static void TestArrayCopyZeroLength()
    {
        int[] src = new int[] { 1 };
        int[] dest = new int[] { 2 };
        Array.Copy(src, dest, 0);
        Assert.True(dest[0] == 2, "Array.Copy: 0 length is no-op");
    }

    private static void TestArrayCopyOverlap()
    {
        int[] arr = new int[] { 0, 1, 2, 3, 4, 5, 6, 7 };
        // Copy {0, 1, 2, 3} to indices 2, 3, 4, 5
        Array.Copy(arr, 0, arr, 2, 4);

        bool passed = arr[0] == 0 && arr[1] == 1 &&
                     arr[2] == 0 && arr[3] == 1 &&
                     arr[4] == 2 && arr[5] == 3 &&
                     arr[6] == 6 && arr[7] == 7;
        Assert.True(passed, "Array.Copy: overlapping regions");
    }

    // ==================== Cmdline Parsing Tests ====================
    // Bootloader/limine.conf passes `cmdline: arg1 arg2 arg3`. These tests
    // walk the full path: limine -> kmain -> __build_argv -> ArgvParser ->
    // NativeAOT __managed__Main -> Environment.GetCommandLineArgs().

    private static void TestCmdlineArgCount()
    {
        string[] args = Environment.GetCommandLineArgs();
        Assert.Equal(ExpectedArgvLength, args.Length, "Cmdline: argv0 + 3 parsed args");
    }

    private static void TestCmdlineArgv0()
    {
        string[] args = Environment.GetCommandLineArgs();
        Assert.True(args.Length >= 1, "Cmdline: argv has argv[0]");
        Assert.True(args[0] == "cosmos", "Cmdline: argv[0] is \"cosmos\"");
    }

    private static void TestCmdlineArgValues()
    {
        string[] args = Environment.GetCommandLineArgs();
        Assert.True(args.Length >= ExpectedArgvLength, "Cmdline: argv has 3 parsed args");
        Assert.True(args[1] == "arg1", "Cmdline: argv[1] == arg1");
        Assert.True(args[2] == "arg2", "Cmdline: argv[2] == arg2");
        Assert.True(args[3] == "arg3", "Cmdline: argv[3] == arg3");
    }

    private class SimpleStringComparer : IEqualityComparer<string>
    {
        public bool Equals(string x, string y) => x == y || (x != null && y != null && x.Equals(y));
        public int GetHashCode(string obj) => obj?.GetHashCode() ?? 0;
    }

    // ==================== VirtualToPhysical ====================

    // Non-GC static: NativeAOT places primitive statics in the kernel
    // image's data section, i.e. the top-2GiB kernel window — exactly the
    // address class VirtualToPhysical must refuse to "translate".
    private static ulong s_v2pImageProbe;

    private static unsafe ulong HhdmOffset()
        => Cosmos.Kernel.Boot.Limine.Limine.HHDM.Response != null
            ? Cosmos.Kernel.Boot.Limine.Limine.HHDM.Response->Offset
            : 0;

    // On x64 the allocator hands out HHDM aliases (RamStart = HHDM + phys)
    // and translation is exact offset subtraction; on arm64 the heap lives
    // in the identity-mapped low range and the same call must pass through
    // unchanged. Pin the translation contract for whichever space the
    // allocator actually uses on this arch.
    private static unsafe void TestV2PHhdmAliasTranslates()
    {
        ulong hhdm = HhdmOffset();
        Assert.True(hhdm != 0, "Limine HHDM response must be present");

        void* page = PageAllocator.AllocPages(PageType.Unmanaged, 1, zero: true);
        Assert.True(page != null, "page allocation must succeed");

        ulong va = (ulong)page;
        ulong phys = PageAllocator.VirtualToPhysical(va);
        if (va >= hhdm)
        {
            Assert.True(phys == va - hhdm, "HHDM alias must translate by exact offset subtraction");
        }
        else
        {
            Assert.True(phys == va, "identity-space allocation must pass through unchanged");
        }

        PageAllocator.Free(page);
    }

    // Values below the HHDM base look already-physical and must pass
    // through unchanged — storage drivers hand such values straight to
    // device doorbells.
    private static void TestV2PPhysicalPassesThrough()
    {
        ulong phys = PageAllocator.VirtualToPhysical(PhysicalProbeAddress);
        Assert.True(phys == PhysicalProbeAddress, "already-physical values must pass through unchanged");
    }

    // Kernel-image addresses (statics, code) are higher-half but NOT HHDM
    // aliases: subtracting the HHDM offset from one yields a garbage
    // physical address — silent DMA corruption. The translation must
    // reject them loudly instead of returning the bogus value.
    private static void TestV2PKernelImageRejected()
    {
        ulong va = V2PProbeAddress();
        Assert.True(va >= KernelImageWindowBase, "a primitive static must live in the kernel image window");
        Assert.True(V2PRejects(va), "VirtualToPhysical must reject kernel-image addresses instead of fabricating a physical address");
    }

    private static unsafe ulong V2PProbeAddress()
        => (ulong)Unsafe.AsPointer(ref s_v2pImageProbe);

    // Single try/catch in its own helper (arm64 EH inlining quirk).
    private static bool V2PRejects(ulong virtualAddress)
    {
        try
        {
            PageAllocator.VirtualToPhysical(virtualAddress);
            return false;
        }
        catch (ArgumentOutOfRangeException)
        {
            return true;
        }
    }

    /// <summary>Pages of the run <see cref="TestPageCountsMatchTheRat"/> allocates.</summary>
    private const ulong CountedRunPages = 3;

    // GetPageCountsByType reads counts that AllocPages and Free keep, since the
    // live-debug snapshot calls it from the timer tick: it scanned the RAT, one
    // byte per page of RAM every 100 ms, and took a sixth of the CPU of a
    // PegasiOS page load under emulation. The counts must stay what a scan of
    // the RAT finds, across a single page, a run and the frees of both.
    private static unsafe void TestPageCountsMatchTheRat()
    {
        void* page = PageAllocator.AllocPages(PageType.Unmanaged, 1);
        void* run = PageAllocator.AllocPages(PageType.HeapLarge, CountedRunPages);
        Assert.True(page != null && run != null, "page allocations must succeed");

        bool whileHeld = PageCountsMatchTheRat();
        PageAllocator.Free(run);
        PageAllocator.Free(page);
        bool afterFree = PageCountsMatchTheRat();

        Assert.True(whileHeld, "the page counts must match the RAT while a page and a run are held");
        Assert.True(afterFree, "the page counts must match the RAT once they are freed");
    }

    // Counts and scan are read with interrupts masked, so no page is allocated
    // in between, and the scan's tallies live on the stack for the same reason.
    private static unsafe bool PageCountsMatchTheRat()
    {
        ulong* scanned = stackalloc ulong[256];
        for (int i = 0; i < 256; i++)
        {
            scanned[i] = 0;
        }

        ulong empty, gcHeap, heapSmall, heapMedium, heapLarge, unmanaged, pageDirectory, pageAllocator, smt, extension, unknown;
        using (InternalCpu.DisableInterruptsScope())
        {
            PageAllocator.GetPageCountsByType(out empty, out gcHeap, out heapSmall, out heapMedium, out heapLarge,
                out unmanaged, out pageDirectory, out pageAllocator, out smt, out extension, out unknown);

            byte* rat = (byte*)PageAllocator.RatAddress;
            for (ulong i = 0; i < PageAllocator.TotalPageCount; i++)
            {
                scanned[rat[i]]++;
            }
        }

        ulong known = 0;
        PageType[] types = [PageType.Empty, PageType.GCHeap, PageType.HeapSmall, PageType.HeapMedium, PageType.HeapLarge,
            PageType.Unmanaged, PageType.PageDirectory, PageType.PageAllocator, PageType.SMT, PageType.Extension];
        foreach (PageType type in types)
        {
            known += scanned[(byte)type];
        }

        Console.WriteLine($"[PageCounts] counted empty={empty} unmanaged={unmanaged} heapLarge={heapLarge} extension={extension}, scanned {scanned[(byte)PageType.Empty]} {scanned[(byte)PageType.Unmanaged]} {scanned[(byte)PageType.HeapLarge]} {scanned[(byte)PageType.Extension]}");

        return empty == scanned[(byte)PageType.Empty]
            && gcHeap == scanned[(byte)PageType.GCHeap]
            && heapSmall == scanned[(byte)PageType.HeapSmall]
            && heapMedium == scanned[(byte)PageType.HeapMedium]
            && heapLarge == scanned[(byte)PageType.HeapLarge]
            && unmanaged == scanned[(byte)PageType.Unmanaged]
            && pageDirectory == scanned[(byte)PageType.PageDirectory]
            && pageAllocator == scanned[(byte)PageType.PageAllocator]
            && smt == scanned[(byte)PageType.SMT]
            && extension == scanned[(byte)PageType.Extension]
            && unknown == PageAllocator.TotalPageCount - known;
    }
}

internal enum TestEnum
{
    ValueA,
    ValueB,
    ValueC
}

// Test struct for boxing and collection tests
internal struct TestPoint
{
    public int X;
    public int Y;
}

// Struct with a reference field: ValueType.Equals compares it field by field
internal struct TestTaggedValue
{
    public int Value;
    public string? Tag;
}

// Record struct with a reference field: the compiler generates its own Equals
internal readonly record struct TestTaggedRecord(int Value, string Tag);
