// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

namespace Cosmos.Tests.NativeWrapper;

/// <summary>
/// An object whose constructor <see cref="HandlerObjectPlug"/> replaces.
/// </summary>
public class HandlerObject
{
    public HandlerObject(List<string> steps, Exception? failure)
    {
        steps.Add("not plugged");
    }
}
