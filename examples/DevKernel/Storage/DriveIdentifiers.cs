using System;

namespace DevKernel.Storage;

/// <summary>
/// Developer-selected presentation policy. This DevKernel chooses alphabetic
/// disk names and one-based partition numbers; Cosmos's block-device API
/// still uses stable device instances and internal indices.
/// </summary>
internal interface IDriveIdentifierPolicy
{
    string Drive(int zeroBasedDisk);
    string Partition(int zeroBasedPartition);
    bool TryDrive(string name, out int zeroBasedDisk);
    bool TryPartition(string name, out int zeroBasedPartition);
}

/// <summary>Bijective base-26: A..Z, AA..AZ, BA..ZZ, AAA.. (no three-letter limit).</summary>
internal sealed class AlphabeticDriveIdentifiers : IDriveIdentifierPolicy
{
    public string Drive(int zeroBasedDisk)
    {
        if (zeroBasedDisk < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(zeroBasedDisk));
        }

        ulong number = (ulong)zeroBasedDisk + 1;
        string value = string.Empty;
        do
        {
            number--;
            value = (char)('A' + (int)(number % 26)) + value;
            number /= 26;
        }
        while (number > 0);
        return value;
    }

    public string Partition(int zeroBasedPartition) => (zeroBasedPartition + 1).ToString();

    public bool TryDrive(string name, out int zeroBasedDisk)
    {
        zeroBasedDisk = -1;
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        ulong value = 0;
        for (int i = 0; i < name.Length; i++)
        {
            char digit = char.ToUpperInvariant(name[i]);
            if (digit < 'A' || digit > 'Z')
            {
                return false;
            }
            ulong parsedDigit = (ulong)(digit - 'A' + 1);
            const ulong maxValue = (ulong)int.MaxValue + 1;
            if (value > (maxValue - parsedDigit) / 26)
            {
                return false;
            }
            value = value * 26 + parsedDigit;
        }
        zeroBasedDisk = (int)(value - 1);
        return true;
    }

    public bool TryPartition(string name, out int zeroBasedPartition)
    {
        zeroBasedPartition = -1;
        if (!int.TryParse(name, out int number) || number <= 0)
        {
            return false;
        }
        zeroBasedPartition = number - 1;
        return true;
    }
}
