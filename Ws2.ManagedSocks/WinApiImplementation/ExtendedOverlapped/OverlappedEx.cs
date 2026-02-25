using System.Runtime.InteropServices;
using Ws2.ManagedSocks.NativeComponents.SafeHandles;
using Overlapped = Ws2.ManagedSocks.NativeComponents.Structures.Overlapped;

namespace Ws2.ManagedSocks.WinApiImplementation.ExtendedOverlapped
{
    /// <summary>
    /// Managed counterpart of the native overlapped I/O completion callback.
    /// Called by the IoCompletionCallback trampoline to pass control to the client code.
    /// </summary>
    /// <param name="instance">TP_CALLBACK_INSTANCE (nint) to be used with very specific functions.</param>
    /// <param name="managedContext">Per-operation context defined in <see cref="ManagedOverlapped"/>.</param>
    /// <param name="managedOverlapped">Modified overlapped structure which contains native overlapped structure.</param>
    /// <param name="ioResult">NO_ERROR on success, any other value otherwise.</param>
    /// <param name="numberOfBytesTransferred">Number of bytes transferred as a result of this operation.</param>
    /// <param name="threadPoolIo">PTP_IO (ThreadPoolIoSafeHandle) structure.</param>
    internal unsafe delegate void ManagedIoCompletionCallback(
        nint instance,
        object? managedContext,
        OverlappedEx* managedOverlapped,
        uint ioResult,
        nuint numberOfBytesTransferred,
        ThreadPoolIoSafeHandle threadPoolIo
    );

    /// <summary>
    /// Allows to pass additional managed data alongside the native Overlapped structure.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct OverlappedEx
    {
        /// <summary>
        /// Native Overlapped structure.
        /// </summary>
        public Overlapped NativeOverlapped;

        /// <summary>
        /// GCHandle passed as an IntPtr (nint) to allow retrieval of managed data from callbacks.
        /// Must be <see cref="ManagedOverlapped"/>
        /// </summary>
        public nint ManagedGCHandle;
    }
}
