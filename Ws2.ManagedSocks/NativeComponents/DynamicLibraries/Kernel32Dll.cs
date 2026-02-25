using System.Runtime.InteropServices;
using Ws2.ManagedSocks.NativeComponents.SafeHandles;
using Ws2.ManagedSocks.NativeComponents.Structures;

namespace Ws2.ManagedSocks.NativeComponents.DynamicLibraries;

/// <summary>
/// Provides a container for native method imports from the Windows Kernel32.dll library.
/// </summary>
/// <remarks>This class is intended for internal use and contains P/Invoke signatures for
/// interoperability with Windows system APIs. It is not intended to be used directly in application code.</remarks>
internal static partial class Kernel32Dll
{
    private const string Kernel32DllName = "Kernel32.dll";

    /// <summary>
    /// Represents the error code indicating that an overlapped I/O operation is in progress.
    /// Matches WSA_IO_PENDING.
    /// </summary>
    /// <remarks>Use this error code with ConnectEx, AcceptEx, WSASend, WSARecv to detect whether it has started successfully.</remarks>
    public const int ErrorIoPending = 997;

    /// <summary>
    /// Represents the error code indicating a successful IO operation.
    /// </summary>
    public const int ErrorSuccess = 0;

    /// <summary>
    /// Code for the IO operation that was aborted (Possibly with CancelIoEx).
    /// </summary>
    public const int ErrorOperationAborted = 995;

    /// <summary>
    /// Returned when an operation could not find the specified file or resource.
    /// Also returned by CancelIoEx when there are no operations to cancel.
    /// </summary>
    public const int ErrorNotFound = 1168;

    /// <summary>
    /// Represents a callback method that is invoked when an asynchronous I/O operation completes.
    /// Used with CreateThreadpoolIo and related functions.
    /// </summary>
    /// <remarks>This delegate is used in interop scenarios to handle the
    /// completion of asynchronous I/O requests. Callers should ensure that all pointer parameters remain valid for
    /// the duration of the callback execution.</remarks>
    /// <param name="callbackInstance">A handle or identifier for the threadpool instance associated with the I/O operation. The meaning of this value is
    /// defined by the caller's context. Do not use directly.</param>
    /// <param name="context">A pointer to a user-defined context or state object associated with the I/O operation. This value may be
    /// null if no context is provided.</param>
    /// <param name="overlapped">A pointer to an overlapped structure that contains information about the completed I/O operation.</param>
    /// <param name="ioResult">The result code of the I/O operation. Typically corresponds to a system error code indicating success or
    /// failure.</param>
    /// <param name="numberOfBytesTransferred">A variable that receives the number of bytes transferred during the I/O operation.</param>
    /// <param name="threadpoolIo">A threadpool IO handle used in related functions.</param>
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public unsafe delegate void IoCompletionCallback(
        nint callbackInstance,
        void* context,
        void* overlapped,
        uint ioResult,
        nuint numberOfBytesTransferred,
        nint threadpoolIo
    );

    /// <summary>
    /// Must be used immediately after a P/Invoke call to retrieve the last error code set by the called function.
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/errhandlingapi/nf-errhandlingapi-getlasterror"/>
    /// </summary>
    public static int GetLastError() => Marshal.GetLastPInvokeError();

    /// <summary>
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/threadpoolapiset/nf-threadpoolapiset-createthreadpoolio"/>
    /// </summary>
    [LibraryImport(libraryName: Kernel32DllName, EntryPoint = "CreateThreadpoolIo", SetLastError = true)]
    public static unsafe partial ThreadPoolIoSafeHandle CreateThreadpoolIo(
        nint ioObject,
        IoCompletionCallback ioCompletionCallback,
        void* context,
        nint threadpoolCallbackEnvironment
    );

    /// <summary>
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/threadpoolapiset/nf-threadpoolapiset-startthreadpoolio"/>
    /// </summary>
    [LibraryImport(libraryName: Kernel32DllName, EntryPoint = "StartThreadpoolIo")]
    public static unsafe partial void StartThreadpoolIo(ThreadPoolIoSafeHandle threadpoolIo);

    /// <summary>
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/threadpoolapiset/nf-threadpoolapiset-cancelthreadpoolio"/>
    /// </summary>
    [LibraryImport(libraryName: Kernel32DllName, EntryPoint = "CancelThreadpoolIo")]
    public static unsafe partial void CancelThreadpoolIo(ThreadPoolIoSafeHandle threadpoolIo);

    /// <summary>
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/threadpoolapiset/nf-threadpoolapiset-waitforthreadpooliocallbacks"/>
    /// </summary>
    [LibraryImport(libraryName: Kernel32DllName, EntryPoint = "WaitForThreadpoolIoCallbacks")]
    public static unsafe partial void WaitForThreadpoolIoCallbacks(
        ThreadPoolIoSafeHandle threadpoolIo,
        int fCancelPendingCallbacks
    );

    /// <summary>
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/threadpoolapiset/nf-threadpoolapiset-closethreadpoolio"/>
    /// </summary>
    /// <param name="threadpoolIo"></param>
    [LibraryImport(libraryName: Kernel32DllName, EntryPoint = "CloseThreadpoolIo")]
    public static unsafe partial void CloseThreadpoolIo(nint threadpoolIo);

    /// <summary>
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/ioapiset/nf-ioapiset-cancelioex"/>
    /// </summary>
    [LibraryImport(libraryName: Kernel32DllName, EntryPoint = "CancelIoEx", SetLastError = true)]
    public static unsafe partial int CancelIoEx(
        nint ioObject,
        Structures.Overlapped* lpOverlapped
    );
}