using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using Ws2.ManagedSocks.NativeComponents.DynamicLibraries;

namespace Ws2.ManagedSocks.NativeComponents.SafeHandles;

/// <summary>
/// Represents a safe handle for a native socket resource, ensuring that the underlying socket handle is released
/// reliably when no longer needed.
/// </summary>
/// <remarks>
/// This class encapsulates the lifetime management of a native socket handle, automatically
/// releasing the handle using the "closesocket" system call when disposed or finalized.
/// </remarks>
internal sealed class SocketSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public SocketSafeHandle()
        : base(ownsHandle: true)
    {
    }

    public SocketSafeHandle(nint existingHandle, bool ownsHandle)
        : base(ownsHandle)
    {
        SetHandle(existingHandle);
    }

    /// <summary>
    /// Uses Ws2_32.dll's closesocket function to release the socket handle.
    /// </summary>
    /// <returns></returns>
    protected override bool ReleaseHandle()
    {
        int result = Ws2Dll.CloseSocket(handle);
        if (result == Ws2Dll.SocketError)
        {
            Debug.Fail($"[ERROR] Failed to close socket handle with WSAGetLastError set to {Ws2Dll.WsaGetLastError()}.");
            return false;
        }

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
    public T ScopedUse<T>(Func<nint, T> action)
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