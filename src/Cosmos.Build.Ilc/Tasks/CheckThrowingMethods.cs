// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Build.Framework;

namespace Cosmos.Build.Ilc.Tasks;

/// <summary>
/// Decides what the methods ILC could not compile do to the build. ILC gives
/// such a method a body that throws, for example when it needs an assembly the
/// kernel does not have, and with <c>--resilient</c> only prints a line about
/// it. A method of a library becomes a warning, any other one an error.
/// </summary>
/// <remarks>
/// A library can ship code for an assembly it does not need, and a kernel that
/// never calls that code runs without it, as a .NET program does. The kernel,
/// its plugs, the Cosmos assemblies and the .NET ones are compiled together:
/// a method of theirs that always throws is a mistake in one of them, such as a
/// plug that calls a method which is gone.
/// </remarks>
public class CheckThrowingMethods : Microsoft.Build.Utilities.Task
{
    // What ILC reports the same method under without --resilient.
    private const string Origin = "ILC";
    private const string Subcategory = "AOT analysis";
    private const string Code = "IL1005";

    private const string CosmosPrefix = "Cosmos.";

    // Method '[Assembly]Namespace.Type.Method()' will always throw because: Reason
    private static readonly Regex s_throwingMethod = new(
        @"Method '(?<method>(\[(?<assembly>[^\]]+)\])?.+)' will always throw because: (?<reason>.+)$",
        RegexOptions.CultureInvariant);

    /// <summary>The lines ILC printed.</summary>
    [Required]
    public ITaskItem[] CompilerOutput { get; set; } = [];

    /// <summary>
    /// The assemblies the kernel references. The Cosmos ones among them are not
    /// taken for libraries.
    /// </summary>
    [Required]
    public ITaskItem[] References { get; set; } = [];

    /// <summary>The names of the referenced assemblies that hold plugs.</summary>
    public ITaskItem[] PlugAssemblies { get; set; } = [];

    public override bool Execute()
    {
        HashSet<string> libraries = new(
            References
                .Select(reference => Path.GetFileNameWithoutExtension(reference.ItemSpec))
                .Where(name => !name.StartsWith(CosmosPrefix, StringComparison.OrdinalIgnoreCase)),
            StringComparer.OrdinalIgnoreCase);
        libraries.ExceptWith(PlugAssemblies.Select(plugs => plugs.ItemSpec));

        foreach (ITaskItem line in CompilerOutput)
        {
            Match match = s_throwingMethod.Match(line.ItemSpec);
            if (!match.Success)
            {
                continue;
            }

            string message = $"{match.Groups["method"].Value}: Method will always throw because: {match.Groups["reason"].Value}";
            if (libraries.Contains(match.Groups["assembly"].Value))
            {
                Log.LogWarning(Subcategory, Code, helpKeyword: null, file: Origin, 0, 0, 0, 0, message);
            }
            else
            {
                Log.LogError(Subcategory, Code, helpKeyword: null, file: Origin, 0, 0, 0, 0, message);
            }
        }

        return !Log.HasLoggedErrors;
    }
}
