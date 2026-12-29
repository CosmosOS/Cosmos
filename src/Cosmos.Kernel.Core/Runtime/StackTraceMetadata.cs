using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Internal.Metadata.NativeFormat;
using Internal.NativeFormat;
using Internal.Runtime;
using Internal.StackTraceMetadata;

namespace Cosmos.Kernel.Core.Runtime
{
    internal static class StackTraceMetadata
    {
        /// <summary>
        /// Indicates whether stack trace metadata support is enabled.
        /// </summary>
        [FeatureSwitchDefinition("Cosmos.Kernel.Core.Runtime.StackTraceMetadata.IsSupported")]
        public static bool IsSupported => AppContext.TryGetSwitch("Cosmos.Kernel.Core.Runtime.StackTraceMetadata.IsSupported", out bool isEnabled) && isEnabled;

        /// <summary>
        /// Records a return address in the exception's NativeAOT stack trace.
        /// </summary>
        [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "AppendExceptionStackFrame")]
        internal static extern void AppendExceptionStackFrame(Exception ex, object exceptionObj, IntPtr IP, int flags);
    }
}
