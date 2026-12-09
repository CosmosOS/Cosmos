// This code is licensed under the BSD 3-Clause license (see LICENSE for details)
// Persistent guest boot disk assembler.
// The first partition is recreatable firmware/boot content; all other sectors
// are user-owned and are never modified when an existing image is refreshed.
using System.Buffers.Binary;
using System.Text;

internal static class BootDiskBuilder
{
    private const int SectorSize = 512;
    private const uint TotalSectors = 4_194_304;             // 2 GiB virtual disk (sparse on NTFS).
    private const uint BootStart = 2_048;                   // 1 MiB aligned FAT32 partition.
    private const uint BootSectors = 1_048_576;             // 512 MiB boot partition.
    private const uint DataStart = BootStart + BootSectors;
    private const uint DataSectors = TotalSectors - DataStart;
    private const int ReservedSectors = 32;
    private const int FatSectors = 1_024;
    private const int FatCount = 2;
    private const int SectorsPerCluster = 8;
    private const int ClusterBytes = SectorSize * SectorsPerCluster;
    private const uint RootCluster = 2;
    private const string OemMarker = "COSMOSOS";
        private static readonly List<(string Name, byte[] Data)> s_files = [];
    private static uint[] s_fat = [];
    private static uint s_nextCluster = 7;

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length != 3 || (args[0] != "create" && args[0] != "refresh"))
            {
                throw new ArgumentException("Usage: Cosmos.BootDiskBuilder <create|refresh> <disk.img> <iso_root>");
            }
            string imagePath = Path.GetFullPath(args[1]);
            string stage = Path.GetFullPath(args[2]);
            string kernel = Path.Combine(stage, "boot", "DevKernel.elf");
            string config = Path.Combine(stage, "boot", "limine", "limine.conf");
            string bios = Path.Combine(stage, "boot", "limine", "limine-bios.sys");
            string efi = Path.Combine(stage, "EFI", "BOOT", "BOOTX64.EFI");
            foreach (string path in new[] { kernel, config, bios, efi })
            {
                if (!File.Exists(path) || new FileInfo(path).Length == 0)
                {
                    throw new IOException("Boot payload missing or empty: " + path);
                }
            }
            byte[] kernelBytes = File.ReadAllBytes(kernel);
            if (kernelBytes.Length < 4 || kernelBytes[0] != 0x7F || kernelBytes[1] != (byte)'E'
                || kernelBytes[2] != (byte)'L' || kernelBytes[3] != (byte)'F')
            {
                throw new InvalidDataException("DevKernel.elf is not a valid ELF file (ELF magic missing).");
            }
            // Read all inputs before touching an existing disk. Contents and positions
            // of the other partitions remain wholly untouched in refresh mode.
            s_files.Clear();
            s_files.Add(("DevKernel.elf", kernelBytes));
            s_files.Add(("limine.conf", File.ReadAllBytes(config)));
            s_files.Add(("limine-bios.sys", File.ReadAllBytes(bios)));
            s_files.Add(("BOOTX64.EFI", File.ReadAllBytes(efi)));
            long totalPayload = 0;
            foreach ((string _, byte[] payload) in s_files)
            {
                totalPayload += ((long)payload.Length + ClusterBytes - 1) / ClusterBytes;
            }
            if (totalPayload + 5 >= (BootSectors - ReservedSectors - FatCount * FatSectors) / SectorsPerCluster)
            {
                throw new InvalidDataException("Boot payload is too large for the protected FAT32 partition.");
            }
            bool create = args[0] == "create";
            if (create && File.Exists(imagePath))
            {
                throw new IOException("Refusing to overwrite an existing disk: " + imagePath);
            }
            if (!create && !File.Exists(imagePath))
            {
                throw new IOException("Cannot refresh a missing disk: " + imagePath);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(imagePath)!);
            using FileStream stream = new(imagePath,
                create ? FileMode.CreateNew : FileMode.Open,
                FileAccess.ReadWrite, FileShare.None);
            if (create)
            {
                stream.SetLength((long)TotalSectors * SectorSize);
                WritePartitionTable(stream);
            }
            else
            {
                ValidateExistingDisk(stream);
            }
            WriteFat32BootVolume(stream);
            stream.Flush(flushToDisk: true);
            Console.WriteLine(create ? "Created persistent boot disk (data partition UNFORMATTED)." :
                "Refreshed boot partition only; user data partition was NOT touched.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Boot disk build failed: " + ex.Message);
            return 1;
        }
    }

    private static void WritePartitionTable(FileStream stream)
    {
        byte[] mbr = new byte[SectorSize];
        // Limine bios-install supplies stage-1 MBR code AFTER this operation.
        // One boot partition plus one intentionally UNFORMATTED data partition.
        WritePartition(mbr, 446, 0x0C, BootStart, BootSectors, bootable: true);
        WritePartition(mbr, 462, 0x0C, DataStart, DataSectors, bootable: false);
        mbr[510] = 0x55;
        mbr[511] = 0xAA;
        WriteAt(stream, 0, mbr);
    }

    private static void WritePartition(byte[] sector, int offset, byte type, uint start, uint count, bool bootable)
    {
        sector[offset] = bootable ? (byte)0x80 : (byte)0;
        sector[offset + 1] = 0xFE;  // CHS not used; LBA is authoritative.
        sector[offset + 2] = 0xFF;
        sector[offset + 3] = 0xFF;
        sector[offset + 4] = type;
        sector[offset + 5] = 0xFE;
        sector[offset + 6] = 0xFF;
        sector[offset + 7] = 0xFF;
        Put32(sector, offset + 8, start);
        Put32(sector, offset + 12, count);
    }

    private static void ValidateExistingDisk(FileStream stream)
    {
        if (stream.Length != (long)TotalSectors * SectorSize)
        {
            throw new InvalidDataException("Existing disk size differs from the protected Cosmos 2-GiB layout.");
        }
        byte[] mbr = ReadAt(stream, 0, SectorSize);
        if (mbr[510] != 0x55 || mbr[511] != 0xAA || mbr[450] != 0x0C
            || Get32(mbr, 454) != BootStart || Get32(mbr, 458) != BootSectors)
        {
            throw new InvalidDataException("Boot partition identity or geometry changed: refusing ALL writes.");
        }
        // Preserve all non-boot partitions, but reject an overlapping entry
        // rather than accidentally overwriting somebody's data in the ESP.
        for (int slot = 1; slot < 4; slot++)
        {
            int offset = 446 + slot * 16;
            uint start = Get32(mbr, offset + 8);
            uint length = Get32(mbr, offset + 12);
            if (mbr[offset + 4] != 0 && length != 0
                && (ulong)start < (ulong)BootStart + BootSectors
                && (ulong)start + length > BootStart)
            {
                throw new InvalidDataException("Non-boot partition overlaps the boot partition: refusing to refresh.");
            }
        }
        byte[] bpb = ReadAt(stream, (long)BootStart * SectorSize, SectorSize);
        if (Encoding.ASCII.GetString(bpb, 3, OemMarker.Length) != OemMarker ||
            bpb[510] != 0x55 || bpb[511] != 0xAA)
        {
            throw new InvalidDataException("Boot partition signature is missing: refusing ALL writes.");
        }
    }

    private static void WriteFat32BootVolume(FileStream stream)
    {
        // Whole data partition is left entirely intact. Only boot-partition
        // reserved sectors, FATs, directory clusters and payload are updated.
        byte[] boot = new byte[SectorSize];
        boot[0] = 0xEB; boot[1] = 0x58; boot[2] = 0x90;
        Encoding.ASCII.GetBytes(OemMarker).CopyTo(boot, 3);
        Put16(boot, 11, SectorSize);
        boot[13] = SectorsPerCluster;
        Put16(boot, 14, ReservedSectors);
        boot[16] = FatCount;
        Put16(boot, 17, 0);                   // FAT32 has no FAT12 root-directory table.
        boot[21] = 0xF8;
        Put16(boot, 24, 63); Put16(boot, 26, 255);
        Put32(boot, 28, BootStart);           // Number of hidden sectors on the disk.
        Put32(boot, 32, BootSectors);
        Put32(boot, 36, FatSectors);
        Put32(boot, 44, RootCluster);
        Put16(boot, 48, 1); Put16(boot, 50, 6);
        boot[64] = 0x80; boot[66] = 0x29;
        Put32(boot, 67, 0xC0202020);
        Encoding.ASCII.GetBytes("COSMOSBOOT ").CopyTo(boot, 71);
        Encoding.ASCII.GetBytes("FAT32   ").CopyTo(boot, 82);
        boot[510] = 0x55; boot[511] = 0xAA;
        WriteBootSector(stream, 0, boot);
        WriteBootSector(stream, 6, boot);
        byte[] fsInfo = new byte[SectorSize];
        Put32(fsInfo, 0, 0x41615252);
        Put32(fsInfo, 484, 0x61417272);
        Put32(fsInfo, 488, uint.MaxValue);
        Put32(fsInfo, 492, uint.MaxValue);
        Put32(fsInfo, 508, 0xAA550000);
        WriteBootSector(stream, 1, fsInfo);
        WriteBootSector(stream, 7, fsInfo);
        // FAT32 indexes clusters from 2. 2..6 hold the fixed directories.
        s_fat = new uint[FatSectors * SectorSize / 4];
        s_fat[0] = 0x0FFFFFF8;
        s_fat[1] = 0x0FFFFFFF;
        for (int i = 2; i <= 6; i++)
        {
            s_fat[i] = 0x0FFFFFFF;
        }
        s_nextCluster = 7;

        uint kernelStart = WritePayload(stream, s_files[0].Data);
        uint configStart = WritePayload(stream, s_files[1].Data);
        uint biosStart = WritePayload(stream, s_files[2].Data);
        uint efiStart = WritePayload(stream, s_files[3].Data);

        byte[] root = new byte[ClusterBytes];
        AddEntry(root, 0, "EFI", "EFI        ", 0x10, 3, 0);
        AddEntry(root, 1, "boot", "BOOT       ", 0x10, 5, 0);
        WriteCluster(stream, 2, root);

        byte[] efi = NewDirectory(3, 2);
        AddEntry(efi, 2, "BOOT", "BOOT       ", 0x10, 4, 0);
        WriteCluster(stream, 3, efi);
        byte[] efiBoot = NewDirectory(4, 3);
        AddEntry(efiBoot, 2, "BOOTX64.EFI", "BOOTX64 EFI", 0x20, efiStart, s_files[3].Data.Length);
        WriteCluster(stream, 4, efiBoot);

        byte[] bootDir = NewDirectory(5, 2);
        int iBoot = AddEntry(bootDir, 2, "DevKernel.elf", "DEVKERNLELF", 0x20, kernelStart, s_files[0].Data.Length);
        AddEntry(bootDir, iBoot, "limine", "LIMINE     ", 0x10, 6, 0);
        WriteCluster(stream, 5, bootDir);
        byte[] limineDir = NewDirectory(6, 5);
        int iLimine = AddEntry(limineDir, 2, "limine.conf", "LIMINE~1CNF", 0x20, configStart, s_files[1].Data.Length);
        AddEntry(limineDir, iLimine, "limine-bios.sys", "LIMINE~1SYS", 0x20, biosStart, s_files[2].Data.Length);
        WriteCluster(stream, 6, limineDir);

        byte[] fat = new byte[FatSectors * SectorSize];
        for (int c = 0; c < s_fat.Length; c++)
        {
            Put32(fat, c * 4, s_fat[c]);
        }
        WriteBootSector(stream, ReservedSectors, fat);
        WriteBootSector(stream, ReservedSectors + FatSectors, fat);
    }

    private static uint WritePayload(FileStream stream, byte[] content)
    {
        uint count = (uint)Math.Max(1, (content.LongLength + ClusterBytes - 1) / ClusterBytes);
        if ((ulong)s_nextCluster + count >= (ulong)s_fat.Length ||
            (ulong)s_nextCluster + count > (BootSectors - ReservedSectors - FatCount * FatSectors) / SectorsPerCluster + 2)
        {
            throw new InvalidDataException("Kernel and bootloader exceed the FAT32 boot partition capacity.");
        }
        uint start = s_nextCluster;
        for (uint i = 0; i < count; i++)
        {
            uint cluster = s_nextCluster++;
            s_fat[cluster] = i == count - 1 ? 0x0FFFFFFF : cluster + 1;
            int position = checked((int)((long)i * ClusterBytes));
            int available = Math.Min(ClusterBytes, Math.Max(0, content.Length - position));
            if (available == ClusterBytes)
            {
                WriteCluster(stream, cluster, content.AsSpan(position, ClusterBytes));
            }
            else
            {
                byte[] tail = new byte[ClusterBytes];
                if (available > 0)
                {
                    Array.Copy(content, position, tail, 0, available);
                }
                WriteCluster(stream, cluster, tail);
            }
        }
        return start;
    }

    private static byte[] NewDirectory(uint self, uint parent)
    {
        byte[] result = new byte[ClusterBytes];
        PutDirectoryEntry(result, 0, ".          ", 0x10, self, 0);
        PutDirectoryEntry(result, 1, "..         ", 0x10, parent == 2 ? 0u : parent, 0);
        return result;
    }

    private static int AddEntry(byte[] dir, int index, string longName, string shortName, byte attrs, uint cluster, int size)
    {
        if (shortName.Length != 11)
        {
            throw new ArgumentException("FAT short name must be 11 characters.");
        }
        // VFAT long names are mandatory for the Limine config and kernel names.
        // All names fit in at most 2 LFN entries. The short entry is still valid
        // if a utility ignores LFN, and the checksum links the two spellings.
        string reconstructed = shortName[..8].TrimEnd() + (shortName[8..].TrimEnd().Length > 0 ? "." + shortName[8..].TrimEnd() : "");
        if (!longName.Equals(reconstructed, StringComparison.OrdinalIgnoreCase))
        {
            int total = (longName.Length + 13) / 13;
            byte checksum = LfnChecksum(shortName);
            for (int part = total; part >= 1; part--)
            {
                int p = index++ * 32;
                if (p + 32 > dir.Length)
                {
                    throw new InvalidDataException("Directory entry overflow.");
                }
                dir.AsSpan(p, 32).Fill(0xFF);
                dir[p] = (byte)(part | (part == total ? 0x40 : 0));
                dir[p + 11] = 0x0F;
                dir[p + 12] = 0;
                dir[p + 13] = checksum;
                dir[p + 26] = 0; dir[p + 27] = 0;
                int[] positions = [1, 3, 5, 7, 9, 14, 16, 18, 20, 22, 24, 28, 30];
                for (int j = 0; j < positions.Length; j++)
                {
                    int offset = (part - 1) * 13 + j;
                    ushort ch = offset < longName.Length ? longName[offset] :
                        offset == longName.Length ? (ushort)0 : (ushort)0xFFFF;
                    Put16(dir, p + positions[j], ch);
                }
            }
        }
        PutDirectoryEntry(dir, index++, shortName, attrs, cluster, size);
        return index;
    }

    private static byte LfnChecksum(string shortName)
    {
        byte result = 0;
        foreach (char ch in shortName)
        {
            result = (byte)(((result & 1) << 7) + (result >> 1) + (byte)ch);
        }
        return result;
    }

    private static void PutDirectoryEntry(byte[] dir, int index, string name, byte attrs, uint cluster, int size)
    {
        if (name.Length != 11)
        {
            throw new ArgumentException("Invalid FAT short name");
        }
        int p = index * 32;
        Encoding.ASCII.GetBytes(name).CopyTo(dir, p);
        dir[p + 11] = attrs;
        Put16(dir, p + 20, (ushort)(cluster >> 16));
        Put16(dir, p + 26, (ushort)(cluster & 0xFFFF));
        Put32(dir, p + 28, checked((uint)size));
    }

    private static void WriteCluster(FileStream stream, uint cluster, ReadOnlySpan<byte> data)
    {
        long lba = BootStart + ReservedSectors + FatCount * FatSectors + (long)(cluster - 2) * SectorsPerCluster;
        WriteAt(stream, lba * SectorSize, data);
    }
    private static void WriteBootSector(FileStream stream, int relativeLba, ReadOnlySpan<byte> data)
        => WriteAt(stream, ((long)BootStart + relativeLba) * SectorSize, data);
    private static void WriteAt(FileStream stream, long offset, ReadOnlySpan<byte> bytes)
    {
        stream.Position = offset;
        stream.Write(bytes);
    }
    private static byte[] ReadAt(FileStream stream, long offset, int size)
    {
        byte[] result = new byte[size];
        stream.Position = offset;
        stream.ReadExactly(result);
        return result;
    }
    private static void Put16(Span<byte> bytes, int offset, ushort value)
        => BinaryPrimitives.WriteUInt16LittleEndian(bytes.Slice(offset, 2), value);
    private static void Put32(Span<byte> bytes, int offset, uint value)
        => BinaryPrimitives.WriteUInt32LittleEndian(bytes.Slice(offset, 4), value);
    private static uint Get32(ReadOnlySpan<byte> bytes, int offset)
        => BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(offset, 4));
}
