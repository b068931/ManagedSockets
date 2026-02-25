using System.Diagnostics;
using System.Runtime.InteropServices;
using Ws2.ManagedSocks.Exceptions;
using Ws2.ManagedSocks.NativeComponents.Structures;
using Ws2.ManagedSocks.NativeComponents.SafeHandles;

namespace Ws2.ManagedSocks.NativeComponents.DynamicLibraries;

/// <summary>
/// Provides a container for native Windows Sockets (Winsock) interop methods and constants.
/// Consider consulting <see href="https://learn.microsoft.com/en-us/dotnet/standard/native-interop/best-practices"/> for more information.
/// </summary>
/// <remarks>This class is intended for internal use and exposes platform-specific functionality related
/// to the Windows Sockets API.</remarks>
internal static partial class Ws2Dll
{
    private const string Ws2DllName = "Ws2_32.dll";

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int WsaDescriptionLen = 256;

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int WsaSysStatusLen = 128;

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int MaxProtocolChain = 7;

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int WsaProtocolLength = 255;

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int WsaFlagOverlapped = 0x01;

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int SolSocket = 0xffff;

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int SoUpdateAcceptContext = 0x700B;

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int SoUpdateConnectContext = 0x7010;

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int NiMaxServ = 32;

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int NiMaxHost = 1025;

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int NiNumericHost = 0x02;

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int NiNumericServ = 0x08;

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int AiNumericHost = 0x04;

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int AiPassive = 0x01;

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int AfUnspec = 0;

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int SockStream = 1;

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int IpProtoTcp = 6;

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int SocketError = -1;

    /// <summary>
    /// Pulled directly form the Winsock2.h header file.
    /// </summary>
    public const int WsaEConnAborted = 10053;

    /// <summary>
    /// Pulled directly from the Winsock2.h header file.
    /// </summary>
    public const int WsaEConnReset = 10054;

    /// <summary>
    /// Represents a delegate that initiates an overlapped connection on a socket and optionally sends data as part
    /// of the connection process.
    /// </summary>
    /// <remarks>This delegate is intended for use with asynchronous socket operations and requires
    /// proper initialization of the overlapped structure. The caller is responsible for ensuring that all pointers
    /// and handles remain valid for the duration of the operation.</remarks>
    /// <param name="socketHandle">A handle to the socket on which the connection is to be established. Must be a valid, open socket handle.</param>
    /// <param name="socketAddr">A pointer to a structure that specifies the address to connect to. The structure must be compatible with the
    /// socket's address family.</param>
    /// <param name="addrLength">The size, in bytes, of the address structure pointed to by <paramref name="socketAddr"/>.</param>
    /// <param name="lpSendBuffer">A pointer to a buffer containing data to send during the connection process, or <see langword="null"/> if no
    /// data is to be sent.</param>
    /// <param name="dwSendDataLength">The number of bytes to send from the buffer specified by <paramref name="lpSendBuffer"/>. Set to 0 if no
    /// data is to be sent.</param>
    /// <param name="dwBytesSent">On output, receives the number of bytes actually sent during the connection operation.</param>
    /// <param name="lpOverlapped">A reference to an <see cref="Structures.Overlapped"/> structure that is used to manage asynchronous I/O for
    /// the connection operation.</param>
    /// <returns>Returns non-zero value on success, 0 on failure. Use WSAGetLastError for additional info. </returns>
    [UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError = true)]
    public unsafe delegate int ConnectExDelegate(
        nint socketHandle,
        nint socketAddr,
        int addrLength,
        void* lpSendBuffer,
        uint dwSendDataLength,
        uint* dwBytesSent,
        Structures.Overlapped* lpOverlapped
    );

    /// <summary>
    /// Initiates an asynchronous accept operation on a listening socket, allowing the server to accept a new
    /// incoming connection and receive initial data in a single operation.
    /// </summary>
    /// <remarks>This delegate represents the AcceptEx function from the Windows Sockets API, which
    /// enables efficient asynchronous connection acceptance and initial data transfer. The operation completes
    /// asynchronously; completion status and results are available through the provided OVERLAPPED structure. All
    /// socket handles must be valid and properly initialized before calling this delegate.</remarks>
    /// <param name="listenSocketHandle">A handle to the listening socket that is prepared to accept incoming connections.</param>
    /// <param name="acceptSocketHandle">A handle to the socket that will be associated with the accepted connection.</param>
    /// <param name="lpOutputBuffer">A pointer to a buffer that receives both the initial data sent by the client and address information for the
    /// local and remote endpoints.</param>
    /// <param name="dwReceiveDataLength">The number of bytes to receive as initial data from the client during the accept operation.</param>
    /// <param name="dwLocalAddressLength">The number of bytes reserved in the output buffer for storing the local address information.</param>
    /// <param name="dwRemoteAddressLength">The number of bytes reserved in the output buffer for storing the remote address information.</param>
    /// <param name="dwBytesReceived">A pointer to a variable that receives the number of bytes of initial data transferred during the operation.</param>
    /// <param name="lpOverlapped">A pointer to an OVERLAPPED structure that is used to manage the asynchronous operation.</param>
    /// <returns>A value of zero typically indicates failure;
    /// a nonzero value indicates success.</returns>
    [UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError = true)]
    public unsafe delegate int AcceptExDelegate(
        nint listenSocketHandle,
        nint acceptSocketHandle,
        void* lpOutputBuffer,
        uint dwReceiveDataLength,
        uint dwLocalAddressLength,
        uint dwRemoteAddressLength,
        uint* lpdwBytesReceived,
        Structures.Overlapped* lpOverlapped
    );

    /// <summary>
    /// Parses socket address information from a buffer received by AcceptEx and retrieves pointers to the local and
    /// remote socket address structures.
    /// </summary>
    /// <remarks>This delegate is used in conjunction with the AcceptEx function to extract local
    /// and remote socket address information from a buffer after an asynchronous accept operation. The buffer layout
    /// and length parameters must match those used in the AcceptEx call. The caller is responsible for ensuring that
    /// the buffer and pointers remain valid for the duration of the operation.</remarks>
    /// <param name="lpOutputBuffer">A pointer to the buffer that contains the output data from AcceptEx. This buffer must contain both the received
    /// data and the address information.</param>
    /// <param name="dwReceiveDataLength">The number of bytes in the buffer that are used for received data. This value specifies the length of the data
    /// portion within the output buffer.</param>
    /// <param name="dwLocalAddressLength">The number of bytes reserved in the buffer for the local socket address. Must be at least the size of a sockaddr
    /// structure plus 16 bytes.</param>
    /// <param name="dwRemoteAddressLength">The number of bytes reserved in the buffer for the remote socket address. Must be at least the size of a
    /// sockaddr structure plus 16 bytes.</param>
    /// <param name="localSockaddr">A pointer that, on return, receives the address of the local socket address structure within the output buffer.</param>
    /// <param name="localSockaddrLength">A pointer to an integer that, on return, receives the size, in bytes, of the local socket address structure.</param>
    /// <param name="remoteSockaddr">A pointer that, on return, receives the address of the remote socket address structure within the output buffer.</param>
    /// <param name="remoteSockaddrLength">A pointer to an integer that, on return, receives the size, in bytes, of the remote socket address structure.</param>
    [UnmanagedFunctionPointer(CallingConvention.Winapi, SetLastError = true)]
    public unsafe delegate void GetAcceptExSockaddrsDelegate(
        void* lpOutputBuffer,
        uint dwReceiveDataLength,
        uint dwLocalAddressLength,
        uint dwRemoteAddressLength,
        nint* localSockaddr,
        int* localSockaddrLength,
        nint* remoteSockaddr,
        int* remoteSockaddrLength
    );

    /// <summary>
    /// Represents a callback method that is invoked upon completion of an asynchronous I/O operation.
    /// Prefer to use IOCP (I/O Completion Ports) instead of this method where possible.
    /// </summary>
    /// <param name="dwError">The error code resulting from the I/O operation. A value of ErrorSuccess indicates success; otherwise, the value
    /// corresponds to a system error code.</param>
    /// <param name="cbTransferred">The number of bytes that were transferred during the I/O operation.</param>
    /// <param name="lpOverlapped">A reference to the OVERLAPPED structure associated with the completed I/O operation.</param>
    /// <param name="dwFlags">Flags that provide additional information about the completed I/O operation. The meaning of the flags
    /// depends on the specific operation.</param>
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public unsafe delegate void WsaOverlappedCompletionRoutineDelegate(
        uint dwError,
        uint cbTransferred,
        Structures.Overlapped* lpOverlapped,
        uint dwFlags
    );

    /// <summary>
    /// Retrieves the error code from the last Windows Sockets (WSA) operation on the current thread. Internally, uses
    /// GetLastError, as there is notably no difference between WSAGetLastError and GetLastError in modern Windows.
    /// Look into <see href="https://stackoverflow.com/questions/15586224/is-wsagetlasterror-just-an-alias-for-getlasterror"/>.
    /// </summary>
    /// <remarks>Use this method after a P/Invoke call to a Windows Sockets API to obtain the error
    /// code for troubleshooting or conditional logic. The returned value corresponds to standard WSA error codes
    /// defined by the Windows Sockets specification.</remarks>
    /// <returns>An integer representing the error code from the most recent WSA operation. Returns 0 if no error has
    /// occurred.</returns>
    public static int WsaGetLastError() => Marshal.GetLastPInvokeError();

    /// <summary>
    /// Does not set the last error. The error is returned directly.
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/winsock/nf-winsock-wsastartup"/>
    /// </summary>
    [LibraryImport(libraryName: Ws2DllName, EntryPoint = "WSAStartup", SetLastError = false)]
    public static unsafe partial int WsaStartup(
        ushort wVersionRequired, 
        WsaData* lpWsData
    );

    /// <summary>
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/winsock/nf-winsock-wsacleanup"/>
    /// </summary>
    [LibraryImport(libraryName: Ws2DllName, EntryPoint = "WSACleanup", SetLastError = true)]
    public static partial int WsaCleanup();

    /// <summary>
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/ws2tcpip/nf-ws2tcpip-getaddrinfow"/>
    /// </summary>
    [LibraryImport(libraryName: Ws2DllName, EntryPoint = "GetAddrInfoW", StringMarshalling = StringMarshalling.Utf16)]
    public static unsafe partial int GetAddrInfoW(
        string? pNodeName, 
        string? pServiceName, 
        AddrInfoW* pHints, 
        AddrInfoW** ppResult
    );

    /// <summary>
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/ws2tcpip/nf-ws2tcpip-freeaddrinfow"/>
    /// </summary>
    [LibraryImport(libraryName: Ws2DllName, EntryPoint = "FreeAddrInfoW", SetLastError = true)]
    public static unsafe partial void FreeAddrInfoW(
        AddrInfoW* pAddrInfo
    );

    /// <summary>
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/winsock2/nf-winsock2-wsasocketw"/>
    /// </summary>
    [LibraryImport(libraryName: Ws2DllName, EntryPoint = "WSASocketW", SetLastError = true)]
    public static unsafe partial SocketSafeHandle WsaSocketW(
        int addressFamily, 
        int socketType, 
        int protocol,
        WsaProtocolInfoW* lpProtocolInfo,
        uint socketGroup,
        uint dwFlags
    );

    /// <summary>
    /// https://learn.microsoft.com/en-us/windows/win32/api/winsock2/nf-winsock2-listen
    /// </summary>
    [LibraryImport(libraryName: Ws2DllName, EntryPoint = "listen", SetLastError = true)]
    public static partial int Listen(
        SocketSafeHandle socketHandle,
        int backlog
    );

    [LibraryImport(libraryName: Ws2DllName, EntryPoint = "WSAIoctl", SetLastError = true)]
    public static unsafe partial int WsaIoctl(
        SocketSafeHandle socketHandle,
        uint dwIoControlCode,
        void* lpvInBuffer,
        uint cbInBuffer,
        void* lpvOutBuffer,
        uint cbOutBuffer,
        uint* cbBytesReturned,
        Structures.Overlapped* lpOverlapped,
        WsaOverlappedCompletionRoutineDelegate? lpCompletionRoutine
    );

    /// <summary>
    /// Must be additionally configured with SetSocketOption to enable on the socket.
    /// You must use Bind before using ConnectEx.
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/winsock2/nf-winsock2-connect"/>
    /// </summary>
    public static unsafe ConnectExDelegate GetConnectEx(SocketSafeHandle socketHandle)
    {
        if (socketHandle.IsInvalid)
        {
            throw new ArgumentException(
                "Socket handle provided to GetConnectEx is invalid."
            );
        }

        // Use magic numbers from the Windows SDK to get the ConnectEx function pointer.
        const uint sioGetExtensionFunctionPointer = 0xc8000006;
        Structures.Guid wsaIdConnectEx = new()
        {
            Data1 = 0x25a207b9,
            Data2 = 0xddf3,
            Data3 = 0x4660
        };

        wsaIdConnectEx.Data4[0] = 0x8e;
        wsaIdConnectEx.Data4[1] = 0xe9;
        wsaIdConnectEx.Data4[2] = 0x76;
        wsaIdConnectEx.Data4[3] = 0xe5;
        wsaIdConnectEx.Data4[4] = 0x8c;
        wsaIdConnectEx.Data4[5] = 0x74;
        wsaIdConnectEx.Data4[6] = 0x06;
        wsaIdConnectEx.Data4[7] = 0x3e;

        nint pConnectEx = nint.Zero;
        uint bytesReturned = 0;

        int ioctlResult = WsaIoctl(
            socketHandle,
            sioGetExtensionFunctionPointer,
            &wsaIdConnectEx,
            (uint)sizeof(Structures.Guid),
            &pConnectEx,
            (uint)sizeof(nint),
            &bytesReturned,
            null,
            null
        );

        if (ioctlResult == SocketError)
        {
            throw new InternalApiException(
                apiFunctionName: "WsaIoctl",
                errorCode: WsaGetLastError()
            );
        }

        if (bytesReturned != sizeof(nint))
        {
            throw new InternalApiException(
                "Amount bytes returned from WsaIoctl do not match the size of the function pointer."
            );
        }

        // Assume that if the value of the pointer is null, but 
        // WsaIoctl wrote the correct number of bytes, it must be correct.
        Debug.WriteLineIf(
            pConnectEx == nint.Zero,
            "[WARNING] ConnectEx function pointer is null, but sizeof(nint) bytes were received."
        );

        return Marshal.GetDelegateForFunctionPointer<ConnectExDelegate>(
            pConnectEx
        );
    }

    /// <summary>
    /// Must be additionally configured with SetSocketOption to enable on the socket.
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/winsock/nf-winsock-acceptex"/>
    /// </summary>
    public static unsafe AcceptExDelegate GetAcceptEx(SocketSafeHandle socketHandle)
    {
        if (socketHandle.IsInvalid)
        {
            throw new ArgumentException(
                "Socket handle provided to GetAcceptEx is invalid."
            );
        }

        // Use magic numbers from the Windows SDK to get the AcceptEx function pointer.
        const uint sioGetExtensionFunctionPointer = 0xc8000006;
        Structures.Guid wsaIdAcceptEx = new()
        {
            Data1 = 0xb5367df1,
            Data2 = 0xcbac,
            Data3 = 0x11cf
        };

        wsaIdAcceptEx.Data4[0] = 0x95;
        wsaIdAcceptEx.Data4[1] = 0xca;
        wsaIdAcceptEx.Data4[2] = 0x00;
        wsaIdAcceptEx.Data4[3] = 0x80;
        wsaIdAcceptEx.Data4[4] = 0x5f;
        wsaIdAcceptEx.Data4[5] = 0x48;
        wsaIdAcceptEx.Data4[6] = 0xa1;
        wsaIdAcceptEx.Data4[7] = 0x92;

        nint pAcceptEx = nint.Zero;
        uint bytesReturned = 0;
        int ioctlResult = WsaIoctl(
            socketHandle,
            sioGetExtensionFunctionPointer,
            &wsaIdAcceptEx,
            (uint)sizeof(Structures.Guid),
            &pAcceptEx,
            (uint)sizeof(nint),
            &bytesReturned,
            null,
            null
        );

        if (ioctlResult == SocketError)
        {
            throw new InternalApiException(
                apiFunctionName: "WsaIoctl",
                errorCode: WsaGetLastError()
            );
        }

        if (bytesReturned != sizeof(nint))
        {
            throw new InternalApiException(
                "Amount bytes returned from WsaIoctl do not match the size of the function pointer."
            );
        }

        // Assume that if the value of the pointer is null, but 
        // WsaIoctl wrote the correct number of bytes, it must be correct.
        Debug.WriteLineIf(
            pAcceptEx == nint.Zero,
            "[WARNING] AcceptEx function pointer is null, but sizeof(nint) bytes were received."
        );

        return Marshal.GetDelegateForFunctionPointer<AcceptExDelegate>(
            pAcceptEx
        );
    }

    /// <summary>
    /// https://learn.microsoft.com/en-us/windows/win32/api/mswsock/nf-mswsock-getacceptexsockaddrs
    /// </summary>
    public static unsafe GetAcceptExSockaddrsDelegate GetGetAcceptExSockaddrs(SocketSafeHandle socketHandle)
    {
        if (socketHandle.IsInvalid)
        {
            throw new ArgumentException(
                "Socket handle provided to GetGetAcceptExSockaddrs is invalid."
            );
        }

        // Use magic numbers from the Windows SDK to get the GetAcceptExSockaddrs function pointer.
        const uint sioGetExtensionFunctionPointer = 0xc8000006;
        Structures.Guid wsaIdGetAcceptExSockaddrs = new()
        {
            Data1 = 0xb5367df2,
            Data2 = 0xcbac,
            Data3 = 0x11cf
        };

        wsaIdGetAcceptExSockaddrs.Data4[0] = 0x95;
        wsaIdGetAcceptExSockaddrs.Data4[1] = 0xca;
        wsaIdGetAcceptExSockaddrs.Data4[2] = 0x00;
        wsaIdGetAcceptExSockaddrs.Data4[3] = 0x80;
        wsaIdGetAcceptExSockaddrs.Data4[4] = 0x5f;
        wsaIdGetAcceptExSockaddrs.Data4[5] = 0x48;
        wsaIdGetAcceptExSockaddrs.Data4[6] = 0xa1;
        wsaIdGetAcceptExSockaddrs.Data4[7] = 0x92;

        nint pGetAcceptExSockaddrs = nint.Zero;
        uint bytesReturned = 0;
        int ioctlResult = WsaIoctl(
            socketHandle,
            sioGetExtensionFunctionPointer,
            &wsaIdGetAcceptExSockaddrs,
            (uint)sizeof(Structures.Guid),
            &pGetAcceptExSockaddrs,
            (uint)sizeof(nint),
            &bytesReturned,
            null,
            null
        );

        if (ioctlResult == SocketError)
        {
            throw new InternalApiException(
                apiFunctionName: "WsaIoctl",
                errorCode: WsaGetLastError()
            );
        }

        if (bytesReturned != sizeof(nint))
        {
            throw new InternalApiException(
                "Amount bytes returned from WsaIoctl do not match the size of the function pointer."
            );
        }

        // Assume that if the value of the pointer is null, but 
        // WsaIoctl wrote the correct number of bytes, it must be correct.
        Debug.WriteLineIf(
            pGetAcceptExSockaddrs == nint.Zero,
            "[WARNING] AcceptEx function pointer is null, but sizeof(nint) bytes were received."
        );

        return Marshal.GetDelegateForFunctionPointer<GetAcceptExSockaddrsDelegate>(
            pGetAcceptExSockaddrs
        );
    }

    /// <summary>
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/winsock/nf-winsock-setsockopt"/>
    /// </summary>
    [LibraryImport(libraryName: Ws2DllName, EntryPoint = "setsockopt", SetLastError = true)]
    public static unsafe partial int SetSocketOpt(
        SocketSafeHandle socketHandle,
        int level,
        int optionName,
        byte* optionValue,
        int optionLength
    );

    /// <summary>
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/winsock2/nf-winsock2-wsasend"/>
    /// </summary>
    [LibraryImport(libraryName: Ws2DllName, EntryPoint = "WSASend", SetLastError = true)]
    public static unsafe partial int WsaSend(
        SocketSafeHandle socketHandle,
        WsaBuf* lpBuffers,
        uint dwBufferCount,
        uint* lpNumberOfBytesSent,
        uint dwFlags,
        Structures.Overlapped* lpOverlapped,
        WsaOverlappedCompletionRoutineDelegate? lpCompletionRoutine
    );

    /// <summary>
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/winsock2/nf-winsock2-wsarecv"/>
    /// </summary>
    [LibraryImport(libraryName: Ws2DllName, EntryPoint = "WSARecv", SetLastError = true)]
    public static unsafe partial int WsaRecv(
        SocketSafeHandle socketHandle,
        WsaBuf* lpBuffers,
        uint dwBufferCount,
        uint* lpNumberOfBytesRecvd,
        uint* lpFlags,
        Structures.Overlapped* lpOverlapped,
        WsaOverlappedCompletionRoutineDelegate? lpCompletionRoutine
    );

    /// <summary>
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/winsock/nf-winsock-bind"/>
    /// </summary>
    [LibraryImport(libraryName: Ws2DllName, EntryPoint = "bind", SetLastError = true)]
    public static partial int Bind(
        SocketSafeHandle socketHandle,
        nint socketAddress,
        int addressLength
    );

    /// <summary>
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/ws2tcpip/nf-ws2tcpip-getnameinfow"/>
    /// </summary>
    [LibraryImport(libraryName: Ws2DllName, EntryPoint = "GetNameInfoW", SetLastError = true)]
    public static unsafe partial int GetNameInfoW(
        nint socketAddress,
        int addressLength,
        char* pNodeBuffer,
        uint nodeBufferSize,
        char* pServiceBuffer,
        uint serviceBufferSize,
        int flags
    );

    /// <summary>
    /// <see href="https://learn.microsoft.com/en-us/windows/win32/api/winsock/nf-winsock-closesocket"/>
    /// </summary>
    [LibraryImport(libraryName: Ws2DllName, EntryPoint = "closesocket", SetLastError = true)]
    public static partial int CloseSocket(
        nint socketHandle
    );
}