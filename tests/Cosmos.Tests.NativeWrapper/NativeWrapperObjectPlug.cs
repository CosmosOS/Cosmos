using Cosmos.Build.API.Attributes;

namespace Cosmos.Tests.NativeWrapper;

[Plug(typeof(NativeWrapperObject))]
public class NativeWrapperObjectImpl
{
    [PlugMember]
    public static void Ctor(object aThis)
    {
        _ = aThis; // Required by the instance plug signature.
        Console.WriteLine("Plugged ctor");
    }

    [PlugMember]
    public static void Speakg(object aThis)
    {
        _ = aThis; // Required by the instance plug signature.
        Console.WriteLine("bz bz plugged hello");
    }
    [PlugMember]
    public static int InstanceMethod(object aThis, int value)
    {
        _ = aThis; // Required by the instance plug signature.
        return value * 2;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1051:Do not declare visible instance fields", Justification = "The native wrapper fixture deliberately tests field plugging, not property plugging.")]
    [PlugMember] public string InstanceField = "Plugged Hello World";

    [PlugMember] public string InstanceProperty { get; set; } = "Plugged Goodbye World";

    private string _instanceBackingField = "Plugged Backing Field";

    [PlugMember]
    public string InstanceBackingFieldProperty
    {
        get => _instanceBackingField;
        set => _instanceBackingField = value;
    }
}
