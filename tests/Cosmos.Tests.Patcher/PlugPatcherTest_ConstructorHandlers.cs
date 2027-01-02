// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Reflection;
using Cosmos.Patcher;
using Cosmos.Patcher.Patching;
using Cosmos.Tests.NativeWrapper;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Cosmos.Tests.Patcher;

/// <summary>
/// A plugged constructor keeps its call to the base constructor in front of the plug's
/// instructions, so the exception handlers of the plug move by as many instructions.
/// </summary>
[Collection("PatcherTests")]
public class PlugPatcherTest_ConstructorHandlers
{
    [Fact]
    public void PatchAssembly_ConstructorThrowsNothing_RunsTheFinally()
    {
        Assert.Equal(["try", "finally", "end"], RunPluggedConstructor(null));
    }

    [Fact]
    public void PatchAssembly_ConstructorThrows_RunsTheCatch()
    {
        Assert.Equal(["try", "catch", "finally", "end"], RunPluggedConstructor(new InvalidOperationException()));
    }

    [Fact]
    public void PatchAssembly_ConstructorThrows_RunsTheFilteredCatch()
    {
        Assert.Equal(["try", "filtered catch", "finally", "end"], RunPluggedConstructor(new ArgumentException()));
    }

    /// <summary>
    /// Patches the assembly of <see cref="HandlerObject"/>, loads the result and creates one.
    /// </summary>
    /// <param name="failure">What the plug throws in its <c>try</c> block, or <see langword="null"/> for nothing.</param>
    /// <returns>The blocks of the plug that ran, in order.</returns>
    private static List<string> RunPluggedConstructor(Exception? failure)
    {
        string path = typeof(HandlerObject).Assembly.Location;
        using AssemblyDefinition target = AssemblyDefinition.ReadAssembly(path);
        using AssemblyDefinition plugs = AssemblyDefinition.ReadAssembly(path);
        new PlugPatcher(new PlugScanner()).PatchAssembly(target, plugs);

        // A finally block left without its handler ends the test host when it runs, so the handlers
        // are checked before the constructor is called.
        MethodDefinition constructor = target.MainModule.GetType(typeof(HandlerObject).FullName)
            .Methods.Single(method => method.IsConstructor);
        Assert.Equal(
            [ExceptionHandlerType.Catch, ExceptionHandlerType.Filter, ExceptionHandlerType.Finally],
            constructor.Body.ExceptionHandlers.Select(handler => handler.HandlerType));

        using MemoryStream patched = new();
        target.Write(patched);

        Type? type = Assembly.Load(patched.ToArray()).GetType(typeof(HandlerObject).FullName!);
        Assert.NotNull(type);

        List<string> steps = [];
        Activator.CreateInstance(type, steps, failure);
        return steps;
    }
}
