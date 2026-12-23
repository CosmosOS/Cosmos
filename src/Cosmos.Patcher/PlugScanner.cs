using Cosmos.Patcher.Extensions;
using Cosmos.Patcher.Logging;
using Mono.Cecil;

namespace Cosmos.Patcher;

public sealed class PlugScanner
{
    public const string PlugAttributeFullName = "Cosmos.Build.API.Attributes.PlugAttribute";

    public const string PlugMemberAttributeFullName = "Cosmos.Build.API.Attributes.PlugMemberAttribute";

    public const string PlatformSpecificAttributeFullName = "Cosmos.Build.API.Attributes.PlatformSpecificAttribute";

    private readonly IBuildLogger _log;

    public PlugScanner(IBuildLogger? logger = null)
    {
        _log = logger ?? new ConsoleBuildLogger();
        MonoCecilExtensions.Logger = _log;
    }

    public List<TypeDefinition> LoadPlugs(params AssemblyDefinition[] assemblies) => LoadPlugs(null, assemblies);

    public List<TypeDefinition> LoadPlugs(TypeDefinition? targetType = null, params AssemblyDefinition[] assemblies)
    {
        List<TypeDefinition> output =
        [
            ..assemblies
                .SelectMany(assembly => assembly.Modules)
                .SelectMany(module => module.Types)
                .Where(type =>
                {
                    CustomAttribute? plugAttr = type.CustomAttributes
                        .FirstOrDefault(a => a.AttributeType.FullName == PlugAttributeFullName);
                    if (plugAttr == null) { return false; } if (targetType == null) { return true; } string? targetTypeName = plugAttr.GetArgument<string>(named: "TargetName");
                    return targetType.FullName == targetTypeName;
                })
        ];

        foreach (TypeDefinition type in output)
        {
            _log.Debug($"Plug found: {type.Name}");
        }

        return output;
    }

    public List<MethodDefinition> LoadPlugMethods(TypeDefinition plugType) =>
        [.. plugType.Methods.Where(m => m.IsPublic && m.IsStatic)];

    /// <summary>
    /// Lists the candidate assemblies that define the target type of a plug, in
    /// the order the candidates are given.
    /// </summary>
    /// <param name="plugAssemblyPaths">Assemblies whose <c>[Plug]</c> types are read.</param>
    /// <param name="candidateAssemblyPaths">Assemblies that may hold the plugged types.</param>
    /// <returns>The paths of the candidates a plug targets.</returns>
    public IEnumerable<string> FindPluggedAssemblies(IEnumerable<string> plugAssemblyPaths,
                                                      IEnumerable<string> candidateAssemblyPaths)
    {
        return FindPluggedAssembliesWithPlugs(plugAssemblyPaths, candidateAssemblyPaths).Select(a => a.Path);
    }

    /// <summary>
    /// Lists the candidate assemblies that define the target type of a plug, each
    /// with the plug assemblies that target one of its types. A patched assembly
    /// depends on those plug assemblies and on no other, so the build keys its
    /// patch cache on them.
    /// </summary>
    /// <param name="plugAssemblyPaths">Assemblies whose <c>[Plug]</c> types are read.</param>
    /// <param name="candidateAssemblyPaths">Assemblies that may hold the plugged types.</param>
    /// <returns>The plugged candidates, in the order they were given.</returns>
    public IReadOnlyList<PluggedAssembly> FindPluggedAssembliesWithPlugs(IEnumerable<string> plugAssemblyPaths,
                                                                         IEnumerable<string> candidateAssemblyPaths)
    {
        // Target type name -> the plug assemblies that plug it. Matched the way
        // PlugPatcher matches a plug to its target, so a plug assembly listed
        // here is exactly one the patcher applies to the candidate.
        Dictionary<string, List<string>> plugsByTarget = [];
        foreach (string plugPath in plugAssemblyPaths.Where(File.Exists))
        {
            try
            {
                using AssemblyDefinition plugAsm = AssemblyDefinition.ReadAssembly(plugPath);
                foreach (TypeDefinition type in plugAsm.MainModule.Types)
                {
                    CustomAttribute? attr = type.CustomAttributes
                        .FirstOrDefault(a => a.AttributeType.FullName == PlugAttributeFullName);
                    string? target = attr?.GetArgument<string>(named: "TargetName");
                    if (string.IsNullOrEmpty(target))
                    {
                        continue;
                    }

                    if (!plugsByTarget.TryGetValue(target, out List<string>? plugs))
                    {
                        plugs = [];
                        plugsByTarget[target] = plugs;
                    }

                    if (!plugs.Contains(plugPath, StringComparer.OrdinalIgnoreCase))
                    {
                        plugs.Add(plugPath);
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Warn($"[Scanner] Skipping non-.NET or invalid assembly '{plugPath}': {ex.Message}");
            }
        }

        List<PluggedAssembly> plugged = [];
        HashSet<string> added = new(StringComparer.OrdinalIgnoreCase);
        foreach (string candidatePath in candidateAssemblyPaths.Where(File.Exists))
        {
            if (added.Contains(candidatePath))
            {
                continue;
            }

            using AssemblyDefinition? asm = TryReadAssembly(candidatePath);
            if (asm == null)
            {
                continue; // skip invalid/native binaries
            }

            List<string> plugs = [];
            foreach ((string target, List<string> targetPlugs) in plugsByTarget)
            {
                TypeDefinition? type = asm.MainModule.GetType(target) ??
                                       asm.MainModule.Types.FirstOrDefault(x => x.FullName == target);
                if (type == null)
                {
                    continue;
                }

                foreach (string plug in targetPlugs)
                {
                    if (!plugs.Contains(plug, StringComparer.OrdinalIgnoreCase))
                    {
                        plugs.Add(plug);
                    }
                }
            }

            if (plugs.Count > 0)
            {
                added.Add(candidatePath);
                plugged.Add(new PluggedAssembly(candidatePath, plugs));
            }
        }

        return plugged;

        static AssemblyDefinition? TryReadAssembly(string path)
        {
            try
            {
                return AssemblyDefinition.ReadAssembly(path);
            }
            catch
            {
                return null;
            }
        }
    }
}
