// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Security.Cryptography;
using System.Text;
using Cosmos.Build.Patcher.Logging;
using Cosmos.Patcher;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace Cosmos.Build.Patcher.Tasks;

/// <summary>
/// Gives each assembly to patch a key made of what its patched output depends
/// on, and marks the assemblies the key file already records with that key:
/// their output from an earlier build is kept. Two runs of the patcher on the
/// same inputs do not write the same bytes, so the key is made of the inputs,
/// never of the output.
/// </summary>
public sealed class ComputePatchKeysTask : Microsoft.Build.Utilities.Task
{
    // Changed when what goes into a key changes, so that older keys stop matching.
    private const string KeyFormat = "cosmos-patch-key/1";

    /// <summary>The assemblies to patch, each with its <c>PatcherOutputPath</c> metadata.</summary>
    [Required]
    public ITaskItem[] Assemblies { get; set; } = [];

    /// <summary>The plug assemblies the patcher is given.</summary>
    [Required]
    public ITaskItem[] PlugAssemblies { get; set; } = [];

    /// <summary>The platform the patcher is given with <c>--target-platform</c>.</summary>
    [Required]
    public string TargetPlatform { get; set; } = string.Empty;

    /// <summary>
    /// True when the patcher runs with <c>--coverage</c>. Coverage
    /// instrumentation then rewrites the patched outputs in place, so none of
    /// them is kept, and their keys never match those of a build without it.
    /// </summary>
    public bool Coverage { get; set; }

    /// <summary>
    /// The key file of the last run: one line per output, its key, a space and
    /// the full path of the output.
    /// </summary>
    [Required]
    public string KeyFile { get; set; } = string.Empty;

    /// <summary>
    /// <see cref="Assemblies"/> with three more metadata: <c>PatchKey</c>,
    /// <c>PatchKeyLine</c> (the line of the key file for it) and <c>UpToDate</c>
    /// (<c>true</c> when its output is kept).
    /// </summary>
    [Output]
    public ITaskItem[] KeyedAssemblies { get; set; } = [];

    public override bool Execute()
    {
        try
        {
            PlugScanner scanner = new(new MsBuildLogger(Log));
            string[] plugs = [.. PlugAssemblies.Select(p => p.ItemSpec)];
            string[] targets = [.. Assemblies.Select(a => a.ItemSpec)];
            Dictionary<string, IReadOnlyList<string>> plugsByTarget = scanner
                .FindPluggedAssembliesWithPlugs(plugs, targets)
                .ToDictionary(a => a.Path, a => a.PlugAssemblies, StringComparer.OrdinalIgnoreCase);

            Dictionary<string, string> recorded = ReadKeyFile(KeyFile);
            Dictionary<string, string> fileHashes = new(StringComparer.OrdinalIgnoreCase);
            string patcher = typeof(PlugScanner).Assembly.ManifestModule.ModuleVersionId.ToString();

            List<ITaskItem> keyed = [];
            foreach (ITaskItem assembly in Assemblies)
            {
                IReadOnlyList<string> targetPlugs = plugsByTarget.GetValueOrDefault(assembly.ItemSpec) ?? [];
                string key = ComputeKey(assembly.ItemSpec, targetPlugs, patcher, fileHashes);
                string output = Path.GetFullPath(assembly.GetMetadata("PatcherOutputPath"));
                bool upToDate = !Coverage
                                && File.Exists(output)
                                && recorded.TryGetValue(output, out string? recordedKey)
                                && recordedKey == key;

                TaskItem item = new(assembly);
                item.SetMetadata("PatchKey", key);
                item.SetMetadata("PatchKeyLine", $"{key} {output}");
                item.SetMetadata("UpToDate", upToDate ? "true" : "false");
                keyed.Add(item);

                Log.LogMessage(MessageImportance.Low, "Patch key {0} for {1} ({2} plug assemblies target it): {3}",
                    key, assembly.ItemSpec, targetPlugs.Count, upToDate ? "up to date" : "to patch");
            }

            KeyedAssemblies = [.. keyed];
            return true;
        }
        catch (Exception ex)
        {
            Log.LogErrorFromException(ex, true);
            return false;
        }
    }

    // The key of one assembly: everything the patcher reads to write it.
    private string ComputeKey(string target, IReadOnlyList<string> targetPlugs, string patcher,
        Dictionary<string, string> fileHashes)
    {
        StringBuilder text = new();
        text.Append(KeyFormat).Append('\n');
        text.Append("patcher ").Append(patcher).Append('\n');
        text.Append("platform ").Append(TargetPlatform.ToUpperInvariant()).Append('\n');
        text.Append("coverage ").Append(Coverage ? "on" : "off").Append('\n');
        text.Append("target ").Append(HashFile(target, fileHashes)).Append('\n');

        // The patcher reads the target's symbols when a PDB sits next to it and
        // writes them back with the output.
        string symbols = Path.ChangeExtension(target, ".pdb");
        text.Append("symbols ").Append(File.Exists(symbols) ? HashFile(symbols, fileHashes) : "none").Append('\n');

        foreach (string plug in targetPlugs.Order(StringComparer.OrdinalIgnoreCase))
        {
            text.Append("plug ").Append(Path.GetFileName(plug)).Append(' ')
                .Append(HashFile(plug, fileHashes)).Append('\n');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static string HashFile(string path, Dictionary<string, string> fileHashes)
    {
        if (!fileHashes.TryGetValue(path, out string? hash))
        {
            using FileStream stream = File.OpenRead(path);
            hash = Convert.ToHexStringLower(SHA256.HashData(stream));
            fileHashes[path] = hash;
        }

        return hash;
    }

    // Output path -> key, from the lines the last run wrote. A key file from a
    // build before per-assembly keys holds one bare hash and yields nothing.
    private static Dictionary<string, string> ReadKeyFile(string keyFile)
    {
        Dictionary<string, string> recorded = new(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(keyFile))
        {
            return recorded;
        }

        foreach (string line in File.ReadAllLines(keyFile))
        {
            int separator = line.IndexOf(' ');
            if (separator > 0)
            {
                recorded[line[(separator + 1)..]] = line[..separator];
            }
        }

        return recorded;
    }
}
