// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Globalization;
using System.Security.Cryptography;
using Cosmos.Kernel.System.Processes.Elf;

if (args.Length != 3 && args.Length != 4)
{
    Console.Error.WriteLine("Usage: probe <guest-entry-hex> <output.elf>");
    Console.Error.WriteLine("       print <guest-entry-hex> <message.txt> <output.elf>");
    Console.Error.WriteLine("       args <guest-entry-hex> <output.elf>");
    Console.Error.WriteLine("       exit <guest-entry-hex> <output.elf>");
    Console.Error.WriteLine("       fault <guest-entry-hex> <output.elf>");
    Console.Error.WriteLine("       budget <guest-entry-hex> <output.elf>");
    Console.Error.WriteLine("       loop <guest-entry-hex> <output.elf>");
    Console.Error.WriteLine("       script <guest-entry-hex> <source.txt> <output.elf>");
    return 2;
}
try
{
    // Accept the exact entry address displayed by vmelfload for HELLO.ELF;
    // the caller need not manually subtract the ELF entry offset.
    string entryText = args[1].StartsWith("0x", StringComparison.OrdinalIgnoreCase)
        ? args[1][2..] : args[1];
    if (!ulong.TryParse(entryText, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong entry) ||
        entry < Gen3StaticElfImage.EntryOffset)
    {
        throw new ArgumentException("Expected the hexadecimal entry from vmelfload.");
    }
    ulong imageBase = entry - Gen3StaticElfImage.EntryOffset;
    byte[] image;
    if (args.Length == 3 && args[0].Equals("probe", StringComparison.OrdinalIgnoreCase))
    {
        if (!Gen3StaticElfImage.TryCreateDiagnostic(imageBase, out image, execute: true, syscall: true))
        {
            throw new ArgumentException("Invalid diagnostic entry address.");
        }
    }
    else if (args.Length == 3 && args[0].Equals("args", StringComparison.OrdinalIgnoreCase))
    {
        if (!Gen3StaticElfImage.TryCreateArgs(imageBase, out image))
        {
            throw new ArgumentException("Invalid argument ELF entry address.");
        }
    }
    else if (args.Length == 3 && args[0].Equals("loop", StringComparison.OrdinalIgnoreCase))
    {
        if (!Gen3StaticElfImage.TryCreateLoop(imageBase, out image))
        {
            throw new ArgumentException("Invalid loop ELF entry address.");
        }
    }
    else if (args.Length == 3 && args[0].Equals("budget", StringComparison.OrdinalIgnoreCase))
    {
        if (!Gen3StaticElfImage.TryCreateBudget(imageBase, out image))
        {
            throw new ArgumentException("Invalid instruction-budget ELF entry address.");
        }
    }
    else if (args.Length == 3 && args[0].Equals("fault", StringComparison.OrdinalIgnoreCase))
    {
        if (!Gen3StaticElfImage.TryCreateFault(imageBase, out image))
        {
            throw new ArgumentException("Invalid fault ELF entry address.");
        }
    }
    else if (args.Length == 3 && args[0].Equals("exit", StringComparison.OrdinalIgnoreCase))
    {
        if (!Gen3StaticElfImage.TryCreateExit(imageBase, out image))
        {
            throw new ArgumentException("Invalid exit ELF entry address.");
        }
    }
    else if (args.Length == 4 && args[0].Equals("script", StringComparison.OrdinalIgnoreCase))
    {
        using FileStream input = File.OpenRead(args[2]);
        if (input.Length < 1 || input.Length > 4096)
        {
            throw new ArgumentException("Script source must be 1–4096 bytes.");
        }
        byte[] source = new byte[(int)input.Length];
        input.ReadExactly(source);
        if (input.ReadByte() != -1)
        {
            throw new IOException("Script source changed while reading.");
        }
        foreach (byte b in source)
        {
            if (b > 127)
            {
                throw new ArgumentException("Script source must be ASCII.");
            }
        }
        string text = System.Text.Encoding.ASCII.GetString(source).Replace("\r\n", "\n");
        if (text.EndsWith("\n", StringComparison.Ordinal))
        {
            text = text[..^1];
        }
        if (!Gen3StaticElfImage.TryCreateScript(imageBase, text.Split('\n'), out image))
        {
            throw new ArgumentException("Expected up to 8 write/stderr lines (512 output bytes total) followed by exit 0–255.");
        }
    }
    else if (args.Length == 4 && args[0].Equals("print", StringComparison.OrdinalIgnoreCase))
    {
        byte[] message;
        using (FileStream input = File.OpenRead(args[2]))
        {
            if (input.Length < 1 || input.Length > Gen3StaticElfImage.MaxPrintBytes)
            {
                throw new ArgumentException("Message must be 1–512 bytes.");
            }
            message = new byte[(int)input.Length];
            input.ReadExactly(message);
            if (input.ReadByte() != -1)
            {
                throw new IOException("Message changed while reading.");
            }
        }
        if (!Gen3StaticElfImage.TryCreatePrint(imageBase, message, out image))
        {
            throw new ArgumentException("Invalid print command or entry address.");
        }
    }
    else
    {
        throw new ArgumentException("Expected probe, print, args, exit, fault, budget, loop or script with the arguments shown in Usage.");
    }

    string output = args[^1];
    if (!Path.GetExtension(output).Equals(".elf", StringComparison.OrdinalIgnoreCase))
    {
        throw new ArgumentException("Output must have an .elf extension.");
    }
    // Never overwrite an existing executable.
    using (FileStream file = new(output, FileMode.CreateNew, FileAccess.Write, FileShare.None))
    {
        file.Write(image);
        file.Flush(flushToDisk: true);
    }
    Console.WriteLine($"PASS host ELF build: {image.Length} bytes, entry=0x{entry:X}");
    Console.WriteLine($"SHA256: {Convert.ToHexString(SHA256.HashData(image))}");
    Console.WriteLine(output);
    return 0;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
{
    Console.Error.WriteLine("FAIL host ELF build: " + ex.Message);
    return 1;
}
