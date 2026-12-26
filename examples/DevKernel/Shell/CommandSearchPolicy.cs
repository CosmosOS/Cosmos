// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Collections.Generic;

namespace DevKernel.Shell;

/// <summary>Pure, bounded parsing and command-name policy for the mounted command disk.</summary>
internal static class CommandSearchPolicy
{
    internal const int MaxConfigBytes = 4096;
    internal const int MaxDirectories = 8;
    internal const string ConfigPath = "/System/Config/PATH.CFG";

    // Adapted from Cosmospolitan DiskCommandLoader.IsCommandName.
    // Only a bare name or the same name with the ELF suffix is accepted.
    // This intentionally excludes relative/absolute paths and separators.
    internal static bool TryGetFileName(string token, out string name)
    {
        name = string.Empty;
        string stem = token.EndsWith(".elf", StringComparison.OrdinalIgnoreCase)
            ? token[..^4] : token;
        if (!IsComponent(stem, 64))
        {
            return false;
        }

        name = stem + ".elf";
        return true;
    }

    private static bool IsComponent(string value, int limit)
    {
        if (value.Length == 0 || value.Length > limit)
        {
            return false;
        }

        foreach (char c in value)
        {
            if (!(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Accept ordered absolute directory names under /System only.
    /// Blank lines and whole-line comments are allowed. Reject the entire
    /// configuration on malformed input; never fall back to the working directory.</summary>
    internal static bool TryParse(ReadOnlySpan<byte> bytes, out string[] directories)
    {
        directories = [];
        if (bytes.Length == 0 || bytes.Length > MaxConfigBytes)
        {
            return false;
        }

        char[] ascii = new char[bytes.Length];
        for (int i = 0; i < bytes.Length; i++)
        {
            byte b = bytes[i];
            if ((b < 32 && b != 9 && b != 10 && b != 13) || b > 126)
            {
                return false;
            }

            ascii[i] = (char)b;
        }

        List<string> found = new();
        foreach (string raw in new string(ascii).Split('\n'))
        {
            string path = raw.Trim(' ', '\t', '\r');
            if (path.Length == 0 || path[0] == '#')
            {
                continue;
            }

            if (!path.StartsWith("/System/", StringComparison.OrdinalIgnoreCase) || path.Length > 128)
            {
                return false;
            }

            foreach (string component in path[8..].Split('/'))
            {
                if (!IsComponent(component, 64))
                {
                    return false;
                }
            }

            bool duplicate = false;
            foreach (string prior in found)
            {
                if (string.Equals(prior, path, StringComparison.OrdinalIgnoreCase))
                {
                    duplicate = true;
                    break;
                }
            }

            if (!duplicate)
            {
                if (found.Count == MaxDirectories)
                {
                    return false;
                }
                found.Add(path);
            }
        }

        if (found.Count == 0)
        {
            return false;
        }

        directories = found.ToArray();
        return true;
    }
}
