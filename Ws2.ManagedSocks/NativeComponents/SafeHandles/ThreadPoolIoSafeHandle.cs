using System.Diagnostics;
using System.Runtime.InteropServices;
using Ws2.ManagedSocks.NativeComponents.DynamicLibraries;

namespace Ws2.ManagedSocks.NativeComponents.SafeHandles;

/// <summary>
/// Represents a safe handle for a Windows thread pool I/O object, ensuring that the underlying native handle is
/// released reliably.
/// </summary>
/// <remarks>This class is intended for internal use to manage the lifetime of thread pool I/O handles in
/// a safe manner. It inherits from SafeHandle and releases the native resource when no longer
/// needed. Instances of this class should not be created or used directly by application code.</remarks>
internal sealed class ThreadPoolIoSafeHandle : SafeHandle
{
    public ThreadPoolIoSafeHandle()
        : base(invalidHandleValue: IntPtr.Zero, ownsHandle: true)
    {
    }

    public ThreadPoolIoSafeHandle(bool ownsHandle) 
        : base(invalidHandleValue: IntPtr.Zero, ownsHandle)
    {
    }

    public ThreadPoolIoSafeHandle(nint existingHandle, bool ownsHandle) 
        : base(invalidHandleValue: IntPtr.Zero, ownsHandle)
    {
        SetHandle(existingHandle);
    }

    public override bool IsInvalid => handle == IntPtr.Zero;

    /// <summary>
    /// Releases the handle associated with the thread pool I/O object.
    /// </summary>
    /// <remarks>This method is called free the native handle when the object is
    /// disposed or finalized. It should not be called directly from user code.</remarks>
    /// <returns>true if the handle is released successfully; otherwise, false.</returns>
    protected override bool ReleaseHandle()
    {
        Kernel32Dll.CloseThreadpoolIo(handle);
        return true;
    }

    /// <summary>
    /// Executes the specified action delegate with the underlying native handle in a scoped manner.
    /// </summary>
    /// <remarks>Use this method to safely access the native handle for the duration of the provided
    /// action. The handle should not be stored or used outside the scope of the delegate.</remarks>
    /// <typeparam name="T">The type of the value returned by the action delegate.</typeparam>
    /// <param name="action">A delegate that receives the native handle and returns a value of type <typeparamref name="T"/>. Cannot be
    /// null.</param>
    /// <returns>The value returned by the <paramref name="action"/> delegate.</returns>
    /// <exception cref="ObjectDisposedException">Thrown if the handle has been disposed or is invalid.</exception>
    T ScopedUse<T>(Func<nint, T> action)
    {
        ArgumentNullException.ThrowIfNull(action);

        bool success = false;
        DangerousAddRef(ref success);
        Debug.WriteLineIf(!success, "[ERROR] Unexpected false value without exception for DangerousAddRef.");

        try
        {
            return IsInvalid || IsClosed
                ? throw new ObjectDisposedException(nameof(SocketSafeHandle)) 
                : action(DangerousGetHandle());
        }
        finally
        {
            if (success)
                DangerousRelease();
        }
    }
}