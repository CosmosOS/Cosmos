// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Patcher;

/// <summary>
/// An assembly that defines the target type of at least one plug.
/// </summary>
/// <param name="Path">Path of the assembly.</param>
/// <param name="PlugAssemblies">Paths of the plug assemblies whose plugs target one of its types.</param>
public sealed record PluggedAssembly(string Path, IReadOnlyList<string> PlugAssemblies);
