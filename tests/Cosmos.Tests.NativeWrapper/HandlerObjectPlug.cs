// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using Cosmos.Build.API.Attributes;

namespace Cosmos.Tests.NativeWrapper;

/// <summary>
/// The plug of a constructor with a <c>catch</c>, a filtered <c>catch</c> and a <c>finally</c>,
/// each of which writes its name to the list the constructor is given.
/// </summary>
[Plug(typeof(HandlerObject))]
public static class HandlerObjectPlug
{
    [PlugMember(".ctor")]
    public static void Ctor(HandlerObject aThis, List<string> steps, Exception? failure)
    {
        try
        {
            steps.Add("try");

            if (failure is not null)
            {
                throw failure;
            }
        }
        catch (InvalidOperationException)
        {
            steps.Add("catch");
        }
        catch (ArgumentException) when (steps.Count == 1)
        {
            steps.Add("filtered catch");
        }
        finally
        {
            steps.Add("finally");
        }

        steps.Add("end");
    }
}
