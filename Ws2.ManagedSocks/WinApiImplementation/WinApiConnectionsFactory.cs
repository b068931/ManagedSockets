using System.Text;
using System.Diagnostics;
using System.Runtime.InteropServices;

using Ws2.ManagedSocks.CompatibilityInterfaces;
using Ws2.ManagedSocks.Exceptions;
using Ws2.ManagedSocks.Utility;
using Ws2.ManagedSocks.NativeComponents.Structures;
using Ws2.ManagedSocks.NativeComponents.SafeHandles;
using Ws2.ManagedSocks.NativeComponents.DynamicLibraries;
using Ws2.ManagedSocks.WinApiImplementation.ExtendedOverlapped;
using Overlapped = Ws2.ManagedSocks.NativeComponents.Structures.Overlapped;

namespace Ws2.ManagedSocks.WinApiImplementation
{
    /// <summary>
    /// Provides a factory for creating remote network connections using the Windows Sockets API (Winsock) with
    /// asynchronous operations and IO completion ports.
    /// </summary>
    /// <remarks>This factory manages the initialization and cleanup of the underlying Winsock resources and
    /// ensures that only one connection attempt is pending at a time. All connections and listeners created by this
    /// factory share a common root scope for resource management. The class is thread-safe for concurrent use, but only
    /// one Connect operation can be pending at any given time per factory instance. Dispose the factory to release all
    /// associated resources and to clean up Winsock state.</remarks>
    public class WinApiConnectionsFactory : IRemoteConnectionsFactory
    {
        /// <summary>
        /// Represents the information about currently pending Connect operation.
        /// Used for both operation completion and cancellation.
        /// </summary>
        private unsafe class PendingConnectState
        {
            /// <summary>
            /// Handle to the socket on which the Connect operation is performed.
            /// </summary>
            public SocketSafeHandle SocketHandle { get; init; } = null!;

            /// <summary>
            /// This thread pool IO object will be managed by WinApiConnectedSocket, when
            /// it is finally created.
            /// </summary>
            public ThreadPoolIoSafeHandle SocketThreadPoolIo { get; init; } = null!;

            /// <summary>
            /// AddrInfoW pointer representing the remote endpoint address.
            /// </summary>
            public AddrInfoW* RemoteEndPoint { get; init; } = null!;

            /// <summary>
            /// AddrInfoW pointer representing the local endpoint address.
            /// </summary>
            public AddrInfoW* LocalEndPoint { get; init; } = null!;

            /// <summary>
            /// Notifies the client code about the completion of the Connect operation.
            /// </summary>
            public TaskCompletionSource<IRemoteConnection> ConnectionCompletionSource { get; init; } = null!;

            /// <summary>
            /// Cancellation token for the connect operation.
            /// </summary>
            public CancellationToken OperationCancellationToken { get; init; }

            /// <summary>
            /// Cancel callback registration for the connect operation.
            /// </summary>
            public CancellationTokenRegistration? OperationCancellationRegistration { get; set; }

            /// <summary>
            /// Ensure that the object can't be disposed while the callback is running.
            /// </summary>
            public ObjectDisposedSentry DisposeSentry { get; init; } = null!;

            /// <summary>
            /// Allows to ensure that only one Connect operation is pending at any time.
            /// Use Leave method when the operation completes (successfully or with error).
            /// </summary>
            public MutualExclusionSentry<OperationAlreadyPendingException> OperationSentry { get; init; } = null!;

            /// <summary>
            /// Scope where to register the created connection.
            /// </summary>
            public ScopeDependency RootScope { get; init; } = null!;

            /// <summary>
            /// Delegate to the ConnectEx function for this specific socket.
            /// Ensures that it survives up until the operation completes.
            /// </summary>
            public Ws2Dll.ConnectExDelegate ConnectEx { get; init; } = null!;
        }

        /// <summary>
        /// Error message displayed when MutualExclusionSentry fails.
        /// </summary>
        private const string ConnectExMutexError =
            "ConnectEx operation is already running. Consider creating another instance if you need more.";

        /// <summary>
        /// Ensures that only one pending Connect operation exists at any time.
        /// </summary>
        private readonly MutualExclusionSentry<OperationAlreadyPendingException> _mutualExclusionSentry = new();

        /// <summary>
        /// Ensures that object becomes unusable after disposal. Ensures that all operations
        /// complete before disposal starts. Ensures that no new operations start after disposal starts.
        /// </summary>
        private readonly ObjectDisposedSentry _disposeSentry = new(nameof(WinApiConnectionsFactory));

        /// <summary>
        /// This object maintains the root scope for all connections created by this factory.
        /// This also includes all created listeners, and their accepted connections.
        /// </summary>
        private readonly ScopeDependency _rootScope = ScopeDependency.CreateRootScope();

        /// <summary>
        /// Generic IO completion callback delegate which acts as a trampoline to the client managed callback.
        /// </summary>
        private readonly unsafe Kernel32Dll.IoCompletionCallback _ioCompletionCallbackTrampolineDelegate = IoCompletionCallbackTrampoline;

        /// <summary>
        /// Called when the connection action completes on a socket.
        /// </summary>
        private readonly unsafe ManagedIoCompletionCallback _connectionCompletionCallbackDelegate = ConnectExCompletedCallback;

        /// <summary>
        /// Used for cancelling the currently pending Connect operation.
        /// Either completion callback or cancellation function must claim the operation.
        /// </summary>
        private PendingOperation<PendingConnectState> _pendingOperation = new();

        private static unsafe void IoCompletionCallbackTrampoline(
            nint callbackInstance,
            void* context,
            void* overlapped,
            uint ioResult,
            nuint numberOfBytesTransferred,
            nint threadpoolIo) {
            // Validate native callback preconditions. Mostly to guard against calling this directly by mistake.
            Debug.Assert(
                callbackInstance != IntPtr.Zero, 
                "Unexpected NULL in 'callbackInstance' field of IOCP callback.");

            Debug.Assert(
                overlapped != null, 
                "Unexpected NULL value in 'overlapped' field of IOCP callback.");

            Debug.Assert(
                threadpoolIo != IntPtr.Zero,
                "Unexpected NULL in 'threadpoolIo' field of IOCP callback.");

            if (context != null)
            {
                // We won't use "context" field, so a simple debug message is enough.
                Debug.WriteLine($"[WARNING] Unexpected non-NULL address passed in 'context' at { (nint)context }.");
            }

            try
            {
                // In order to be called from the trampoline, the overlapped structure
                // must have the type OverlappedEx. Then, it must contain a valid GCHandle
                // to a ManagedOverlapped object, which contains the actual managed callback.

                OverlappedEx* extendedOverlapped = (OverlappedEx*)overlapped;
                GCHandle managedOverlappedHandle = GCHandle.FromIntPtr(
                    extendedOverlapped->ManagedGCHandle);

                if (managedOverlappedHandle.Target is not ManagedOverlapped)
                {
                    throw new InvalidOperationException(
                        $"The managed overlapped object has an unexpected type '{ 
                            managedOverlappedHandle.Target?.ToString() ?? "NULL" 
                        }'.");
                }

                ManagedOverlapped managedOverlapped = 
                    (ManagedOverlapped)managedOverlappedHandle.Target!;

                // Create a safe handle wrapper around the threadpool IO handle.
                // Callback does not own the handle, so we set ownsHandle to false.
                ThreadPoolIoSafeHandle safeThreadPoolIoHandle = 
                    new(existingHandle: threadpoolIo, ownsHandle: false);

                managedOverlapped.ManagedCompletionCallback(
                    callbackInstance,
                    managedOverlapped.Context,
                    extendedOverlapped,
                    ioResult,
                    numberOfBytesTransferred,
                    safeThreadPoolIoHandle);
            }
            catch (Exception exception)
            {
                // This is a fatal error. We cannot continue execution.
                // Managed exceptions must not escape from this callback.
                Debug.WriteLine($"[FATAL] Exception thrown in IOCP callback: \n { exception }.");
                Environment.Exit(42);
            }
        }

        private static unsafe void ConnectExCompletedCallback(
            nint _,
            object? pendingConnectionState,
            OverlappedEx* extendedOverlapped,
            uint ioResult,
            nuint numberOfBytesTransferred,
            ThreadPoolIoSafeHandle nonOwningThreadPoolIoSafeHandle)
        {
            Debug.Assert(
                extendedOverlapped != null, 
                message: "Unexpected null value in extendedOverlapped in completion callback.");

            PendingOperation<PendingConnectState> operation =
                (PendingOperation<PendingConnectState>)pendingConnectionState!;

            // Entire callback will essentially become no-op if we cannot claim the operation.
            PendingConnectState? connectionDescriptor = operation.TryClaimOperation();

            try
            {
                connectionDescriptor?.DisposeSentry.RunAction(() => 
                {
                    // At this point we own the operation, so no cancellation can occur.
                    connectionDescriptor.OperationCancellationRegistration?.Dispose();
                    switch (ioResult)
                    {
                        case Kernel32Dll.ErrorSuccess:
                            int socketOptionResult = Ws2Dll.SetSocketOpt(
                                socketHandle: connectionDescriptor.SocketHandle,
                                level: Ws2Dll.SolSocket,
                                optionName: Ws2Dll.SoUpdateConnectContext,
                                optionValue: null,
                                optionLength: 0);

                            if (socketOptionResult == Ws2Dll.SocketError)
                            {
                                connectionDescriptor.OperationSentry.Leave(() =>
                                {
                                    connectionDescriptor.SocketHandle.Dispose();
                                    connectionDescriptor.SocketThreadPoolIo.Dispose();
                                    if (!connectionDescriptor.ConnectionCompletionSource.TrySetException(
                                            new InternalApiException("SetSocketOpt (ConnectEx)",
                                                Ws2Dll.WsaGetLastError())))
                                    {
                                        Debug.WriteLine(
                                            $"[WARNING] Ran into data race when trying to set the exception due to " +
                                            $"failure in setsocketopt in ConnectEx. Error code: {
                                                Ws2Dll.WsaGetLastError()
                                            }");
                                    }
                                });

                                break;
                            }

                            // Connection SocketHandle and SocketThreadPoolIo are not captured by the lambda
                            // by the time it runs, so it's safe to dispose them outside the scope.
                            WinApiConnectedSocket newConnectionSocket = connectionDescriptor.RootScope.RegisterScopedObject(
                                socketScope => new WinApiConnectedSocket(
                                    socketHandle: connectionDescriptor.SocketHandle,
                                    socketThreadPoolIo: connectionDescriptor.SocketThreadPoolIo,
                                    socketScope: socketScope));

                            connectionDescriptor.OperationSentry.Leave(() =>
                            {
                                if (!connectionDescriptor.ConnectionCompletionSource.TrySetResult(newConnectionSocket))
                                {
                                    Debug.WriteLine(
                                        "[WARNING] Ran into data race when setting the completion result for the socket connection.");
                                    newConnectionSocket.Dispose();
                                }
                            });

                            break;

                        case Kernel32Dll.ErrorOperationAborted:
                            connectionDescriptor.OperationSentry.Leave(() =>
                            {
                                connectionDescriptor.SocketHandle.Dispose();
                                connectionDescriptor.SocketThreadPoolIo.Dispose();
                                if (!connectionDescriptor.ConnectionCompletionSource.TrySetCanceled(
                                        connectionDescriptor.OperationCancellationToken))
                                {
                                    Debug.WriteLine("[WARNING] Ran into data race when cancelling the task.");
                                }
                            });

                            break;

                        default:
                            connectionDescriptor.OperationSentry.Leave(() =>
                            {
                                connectionDescriptor.SocketHandle.Dispose();
                                connectionDescriptor.SocketThreadPoolIo.Dispose();
                                if (!connectionDescriptor.ConnectionCompletionSource.TrySetException(
                                        new InternalApiException("ConnectEx (Completion)", (int)ioResult)))
                                {
                                    Debug.WriteLine("[WARNING] Ran into data race when setting the exception for the " +
                                                    "ConnectEx task.");
                                }
                            });

                            break;
                    }
                });
            }
            catch (ObjectDisposedException exception)
            {
                Debug.WriteLine($"[WARNING] Factory Disposed while executing ConnectEx callback. Cancel or ensure " +
                                $"that operation completes before Disposing it. Exception: \n { exception }");

                connectionDescriptor?.SocketHandle.Dispose();
                connectionDescriptor?.SocketThreadPoolIo.Dispose();
            }
            finally
            {
                if (connectionDescriptor != null)
                {
                    // No matter what error happens, we must free these objects that
                    // represent the host information about pending connection.
                    Ws2Dll.FreeAddrInfoW(
                        connectionDescriptor.LocalEndPoint);

                    Ws2Dll.FreeAddrInfoW(
                        connectionDescriptor.RemoteEndPoint);
                }

                GCHandle managedOverlappedHandle =
                    GCHandle.FromIntPtr(extendedOverlapped->ManagedGCHandle);

                managedOverlappedHandle.Free();

                // We won't reuse overlapped structures.
                NativeMemory.Free(extendedOverlapped);
            }
        }

#if DEBUG
        private static unsafe void ConnectExCancelledCallback(
            PendingOperation<PendingConnectState> connectOperation,
            bool disposeCancellation)
#else
        private static unsafe void ConnectExCancelledCallback(
            PendingOperation<PendingConnectState> connectOperation)
#endif
        {
            // Try to claim the operation. If we succeed, we must cancel it.
            PendingConnectState? cancelledConnection =
                connectOperation.TryClaimOperation();

            if (cancelledConnection == null)
            {
#if DEBUG
                // Assume that the compiler is smart enough to optimize empty if blocks.
                Debug.WriteLineIf(!disposeCancellation, 
                    message: "[NOTE] Data race when trying to cancel pending connection operation. " +
                             "It has already completed with another result. Or there is no operation.");
#endif
            }
            else
            {
#if DEBUG
                Debug.WriteLineIf(disposeCancellation,
                    message: "[WARNING] Cancelling pending connect operation during " +
                             "WinApiConnectionsFactory disposal");
#endif

                // IOCP callback will do nothing if we claim the operation first.
                // So we must leave the mutual exclusion sentry here.
                cancelledConnection.DisposeSentry.RunAction(() => 
                {
                    int ioCancellationResult = cancelledConnection.SocketHandle.ScopedUse(rawSocketHandle =>
                        Kernel32Dll.CancelIoEx(ioObject: rawSocketHandle, lpOverlapped: null));

                    // ErrorNotFound means that there were no pending operations to cancel.
                    // That is, callback has already started or completed.
                    if (ioCancellationResult == 0 &&
                        Kernel32Dll.GetLastError() != Kernel32Dll.ErrorNotFound)
                    {
                        Debug.WriteLine($"[ERROR] Failed to cancel ConnectEx operation with code { 
                            Kernel32Dll.GetLastError() 
                        }. Thread may be blocked indefinitely.");
                    }

                    // Ensure that our thread pool callback did, in fact, complete before we dispose the handle.
                    Kernel32Dll.WaitForThreadpoolIoCallbacks(
                        threadpoolIo: cancelledConnection.SocketThreadPoolIo, 
                        fCancelPendingCallbacks: 0);

                    // Native memory for OverlappedEx structure and GCHandle are cleaned up in the IOCP callback.
                    cancelledConnection.SocketHandle.Dispose();
                    cancelledConnection.SocketThreadPoolIo.Dispose();

                    Ws2Dll.FreeAddrInfoW(cancelledConnection.LocalEndPoint);
                    Ws2Dll.FreeAddrInfoW(cancelledConnection.RemoteEndPoint);

                    cancelledConnection.OperationCancellationRegistration?.Dispose();
                    cancelledConnection.OperationSentry.Leave(() =>
                    {
                        if (!cancelledConnection.ConnectionCompletionSource.TrySetCanceled(
                                cancelledConnection.OperationCancellationToken))
                        {
                            Debug.WriteLine(
                                "[WARNING] Unexpected failure to cancel asynchronous Connect operation during cancel.");
                        }
                    });
                });
            }
        }

        private static unsafe AddrInfoW* ResolveHost(AddrInfoW* hints, string host, int port)
        {
            AddrInfoW* endpointAddresses = null;
            int localResolveResult = Ws2Dll.GetAddrInfoW(
                pNodeName: host,
                pServiceName: port.ToString(),
                pHints: hints,
                ppResult: &endpointAddresses
            );

            if (localResolveResult != 0)
            {
                throw new InternalApiException("GetAddrInfoW (local)", localResolveResult);
            }

            if (endpointAddresses == null)
            {
                throw new InternalApiException(
                    $"GetAddrInfoW cannot resolve local host for { host }:{ port }.");
            }

            StringBuilder resolvedLogs = new("[INFO] If more than one address available, will use the first one.\n");
            AddrInfoW* iterator = endpointAddresses;
            while (iterator != null)
            {
                resolvedLogs.AppendLine(
                    $"--> Resolved address { host }:{ port }: " +
                    $"Family={ iterator->AiFamily }, " +
                    $"SocketType={ iterator->AiSocketType }, " +
                    $"Protocol={ iterator->AiProtocol }, " +
                    $"AddressLength={ iterator->AiAddrLen }, " +
                    $"CannonName='{ new string(iterator->AiCannonName) }'."
                );

                iterator = iterator->AiNext;
            }

            Debug.Write(resolvedLogs);
            return endpointAddresses;
        }

        public unsafe WinApiConnectionsFactory()
        {
            // Version 2.2. Lower byte is major version, higher byte is minor version.
            const ushort requiredVersion = (2 << 8) | 2;
            WsaData windowsSocketsDllData = default;

            int startupResult = Ws2Dll.WsaStartup(
                requiredVersion,
                &windowsSocketsDllData
            );

            // Non-zero code indicates failure.
            if (startupResult != 0)
            {
                throw new InternalApiException("WSAStartup", startupResult);
            }

            // If the versions do not match, we need to clean up and exit with error.
            if (windowsSocketsDllData.wVersion != windowsSocketsDllData.wHighVersion
                || windowsSocketsDllData.wVersion != requiredVersion)
            {
                // Try to clean up. If it fails, report it as an error.
                int cleanupResult = Ws2Dll.WsaCleanup();
                if (cleanupResult == Ws2Dll.SocketError)
                {
                    throw new InternalApiException("WSACleanup", Ws2Dll.WsaGetLastError());
                }

                throw new InternalApiException("WSAStartup version mismatch.");
            }

            // Report information about loaded Winsock DLL.
            Debug.WriteLine($"[INFO] Loaded Ws2_32.dll with version { windowsSocketsDllData.wVersion }.");

            // Calculate the length of the description string.
            // It is null-terminated ASCII string.
            int szDescriptionLength = 0;
            while (windowsSocketsDllData.szDescription[szDescriptionLength] != 0)
            {
                ++szDescriptionLength;
            }

            Debug.WriteLine($"[INFO] Ws2_32.dll implementation description: { 
                Encoding.ASCII.GetString(windowsSocketsDllData.szDescription, szDescriptionLength)
            }.");

            // Calculate the length of the system status string.
            // It is null-terminated ASCII string.
            int szSystemStatusLength = 0;
            while (windowsSocketsDllData.szSystemStatus[szSystemStatusLength] != 0)
            {
                ++szSystemStatusLength;
            }

            Debug.WriteLine($"[INFO] Ws2_32.dll system status: {
                Encoding.ASCII.GetString(windowsSocketsDllData.szSystemStatus, szSystemStatusLength)
            }.");
        }

        public unsafe Task<IRemoteConnection> ConnectAsync(
            string localHost,
            int localPort,
            string remoteHost,
            int remotePort,
            CancellationToken cancellationToken = default) =>
            _disposeSentry.RunFunc(() => 
                _mutualExclusionSentry.Enter(new OperationAlreadyPendingException(ConnectExMutexError), () =>
        {
            ArgumentNullException.ThrowIfNull(localHost);
            ArgumentNullException.ThrowIfNull(remoteHost);
            ArgumentOutOfRangeException.ThrowIfLessThan(localPort, 0);
            ArgumentOutOfRangeException.ThrowIfLessThan(remotePort, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(localPort, 65535);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(remotePort, 65535);

            // See WinApiRemoteConnectionsListener.AcceptConnectionAsync for explanation.
            cancellationToken.ThrowIfCancellationRequested();

            // Prepare hints for resolving remote endpoint.
            AddrInfoW remoteEndpointHints = default;
            remoteEndpointHints.AiFlags = Ws2Dll.AiNumericHost;
            remoteEndpointHints.AiFamily = Ws2Dll.AfUnspec;
            remoteEndpointHints.AiSocketType = Ws2Dll.SockStream;
            remoteEndpointHints.AiProtocol = Ws2Dll.IpProtoTcp;

            // Prepare hints for resolving local endpoint.
            // AiPassive flag indicates that the address is intended for bind().
            AddrInfoW localEndpointHints = default;
            localEndpointHints.AiFlags = Ws2Dll.AiNumericHost | Ws2Dll.AiPassive;
            localEndpointHints.AiFamily = Ws2Dll.AfUnspec;
            localEndpointHints.AiSocketType = Ws2Dll.SockStream;
            localEndpointHints.AiProtocol = Ws2Dll.IpProtoTcp;

            AddrInfoW* localEndpointAddresses =
                ResolveHost(&localEndpointHints, localHost, localPort);

            AddrInfoW* remoteEndpointAddresses;
            try
            {
                remoteEndpointAddresses =
                    ResolveHost(&remoteEndpointHints, remoteHost, remotePort);
            }
            catch
            {
                _mutualExclusionSentry.Leave(() =>
                {
                    Ws2Dll.FreeAddrInfoW(localEndpointAddresses);
                });

                throw;
            }

            // Create a socket, overlapped flag is crucial for IOCP operations.
            SocketSafeHandle socketHandle = Ws2Dll.WsaSocketW(
                addressFamily: localEndpointAddresses->AiFamily,
                socketType: localEndpointAddresses->AiSocketType,
                protocol: localEndpointAddresses->AiProtocol,
                lpProtocolInfo: null,
                socketGroup: 0,
                dwFlags: Ws2Dll.WsaFlagOverlapped);

            if (socketHandle.IsInvalid)
            {
                _mutualExclusionSentry.Leave(() =>
                {
                    Ws2Dll.FreeAddrInfoW(localEndpointAddresses);
                    Ws2Dll.FreeAddrInfoW(remoteEndpointAddresses);
                });

                throw new InternalApiException("WsaSocketW", Ws2Dll.WsaGetLastError());
            }

            ThreadPoolIoSafeHandle socketThreadPoolIo;
            Ws2Dll.ConnectExDelegate connectExDelegate;

            try
            {
                // Now bind the socket, this is required by the ConnectEx function.
                int socketBindResult = Ws2Dll.Bind(
                    socketHandle,
                    localEndpointAddresses->AiAddr,
                    (int)localEndpointAddresses->AiAddrLen);

                if (socketBindResult == Ws2Dll.SocketError)
                {
                    throw new InternalApiException("bind", Ws2Dll.WsaGetLastError());
                }

                // We are going to obtain the pointer to ConnectEx per socket.
                // However, it almost certainly will be the same for all sockets.
                connectExDelegate =
                    Ws2Dll.GetConnectEx(socketHandle);

                // Only one thread pool IO object can ever be associated with any given handle.
                // So just associate all handles with the trampoline handle which will call the required callback.
                socketThreadPoolIo = socketHandle.ScopedUse(rawSocketHandle => Kernel32Dll.CreateThreadpoolIo(
                    ioObject: rawSocketHandle,
                    ioCompletionCallback: _ioCompletionCallbackTrampolineDelegate,
                    context: null,
                    threadpoolCallbackEnvironment: IntPtr.Zero));

                if (socketThreadPoolIo.IsInvalid)
                {
                    throw new InternalApiException("CreateThreadPoolIo", Kernel32Dll.GetLastError());
                }
            }
            catch
            {
                _mutualExclusionSentry.Leave(() =>
                {
                    Ws2Dll.FreeAddrInfoW(localEndpointAddresses);
                    Ws2Dll.FreeAddrInfoW(remoteEndpointAddresses);

                    socketHandle.Dispose();
                });

                throw;
            }

            // Set up pending connection state, ManagedOverlapped, and OverlappedEx structures.
            PendingConnectState pendingConnection = new()
            {
                SocketHandle = socketHandle,
                SocketThreadPoolIo = socketThreadPoolIo,
                RemoteEndPoint = remoteEndpointAddresses,
                LocalEndPoint = localEndpointAddresses,
                ConnectEx = connectExDelegate,
                OperationCancellationToken = cancellationToken,
#if DEBUG
                OperationCancellationRegistration = cancellationToken.CanBeCanceled 
                    ? cancellationToken.Register(() => 
                        ConnectExCancelledCallback(
                            _pendingOperation, 
                            disposeCancellation: false)) 
                    : null,
#else
                OperationCancellationRegistration = cancellationToken.CanBeCanceled 
                    ? cancellationToken.Register(() => 
                        ConnectExCancelledCallback(_pendingOperation)) 
                    : null,
#endif
                DisposeSentry = _disposeSentry,
                OperationSentry = _mutualExclusionSentry,
                RootScope = _rootScope,
                ConnectionCompletionSource = new TaskCompletionSource<IRemoteConnection>(
                    TaskCreationOptions.RunContinuationsAsynchronously)
            };

            _pendingOperation.SetOperation(pendingConnection);
            ManagedOverlapped managedOverlapped = new()
            {
                ManagedCompletionCallback = _connectionCompletionCallbackDelegate,
                Context = _pendingOperation
            };

            GCHandle managedOverlappedHandle = GCHandle.Alloc(managedOverlapped);
            OverlappedEx* extendedOverlapped = (OverlappedEx*)NativeMemory.AllocZeroed(
                byteCount: (nuint)sizeof(OverlappedEx));

            Debug.Assert(
                extendedOverlapped != null, 
                "Unexpected null reference when trying to allocate OverlappedEx structure.");

            extendedOverlapped->ManagedGCHandle = GCHandle.ToIntPtr(managedOverlappedHandle);
            Kernel32Dll.StartThreadpoolIo(socketThreadPoolIo);

            int connectExResult = socketHandle.ScopedUse(rawSocketHandle => connectExDelegate(
                rawSocketHandle,
                remoteEndpointAddresses->AiAddr,
                (int)remoteEndpointAddresses->AiAddrLen,
                null,
                0,
                null,
                (Overlapped*)extendedOverlapped));

            // ConnectEx either returns false with ERROR_IO_PENDING, or true for immediate completion.
            // Everything else is an error.
            if (connectExResult == 0 && Ws2Dll.WsaGetLastError() != Kernel32Dll.ErrorIoPending)
            {
                // Operation wasn't started, so we must clean up everything ourselves.
                PendingConnectState? localPendingConnection = 
                    _pendingOperation.TryClaimOperation();

                _mutualExclusionSentry.Leave(() =>
                {
                    localPendingConnection?.OperationCancellationRegistration?.Dispose();
                    if (localPendingConnection is null)
                    {
                        Debug.WriteLine("[WARNING] Unexpected null value for pending operation " +
                                        "during its cancellation (connect).");
                    }

                    Ws2Dll.FreeAddrInfoW(localEndpointAddresses);
                    Ws2Dll.FreeAddrInfoW(remoteEndpointAddresses);

                    Kernel32Dll.CancelThreadpoolIo(socketThreadPoolIo);

                    managedOverlappedHandle.Free();
                    NativeMemory.Free(extendedOverlapped);

                    socketHandle.Dispose();
                    socketThreadPoolIo.Dispose();
                });

                throw new InternalApiException("ConnectEx (Extension)", Ws2Dll.WsaGetLastError());
            }

            if (connectExResult != 0)
            {
                Debug.WriteLine("[NOTE] ConnectEx completed synchronously. " +
                                "If you never see the completion, then IOCP was not called.");
            }

            // See WinApiRemoteConnectionsListener.AcceptConnectionAsync for explanation.
            if (cancellationToken.IsCancellationRequested)
            {
                Debug.WriteLine("[NOTE] ConnectEx operation got cancelled" +
                                " during its set up process.");

#if DEBUG
                ConnectExCancelledCallback(_pendingOperation, disposeCancellation: false);
#else
                ConnectExCancelledCallback(_pendingOperation);
#endif
            }

            // IOCP will run unconditionally, so we can return the task now.
            return pendingConnection.ConnectionCompletionSource.Task;
        }));

        public unsafe IRemoteConnectionsListener StartListening(
            string host,
            int port,
            int maximumPendingConnections) => _disposeSentry.RunFunc(() =>
        {
            ArgumentNullException.ThrowIfNull(host);
            ArgumentOutOfRangeException.ThrowIfLessThan(port, 0);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);

            // Prepare hints for resolving local endpoint.
            // AiPassive flag indicates that the address is intended for bind().
            AddrInfoW localEndpointHints = default;
            localEndpointHints.AiFlags = Ws2Dll.AiNumericHost | Ws2Dll.AiPassive;
            localEndpointHints.AiFamily = Ws2Dll.AfUnspec;
            localEndpointHints.AiSocketType = Ws2Dll.SockStream;
            localEndpointHints.AiProtocol = Ws2Dll.IpProtoTcp;

            AddrInfoW* localEndpointAddresses =
                ResolveHost(&localEndpointHints, host, port);

            SocketSafeHandle listeningSocketHandle = Ws2Dll.WsaSocketW(
                addressFamily: localEndpointAddresses->AiFamily,
                socketType: localEndpointAddresses->AiSocketType,
                protocol: localEndpointAddresses->AiProtocol,
                lpProtocolInfo: null,
                socketGroup: 0,
                dwFlags: Ws2Dll.WsaFlagOverlapped);

            if (listeningSocketHandle.IsInvalid)
            {
                Ws2Dll.FreeAddrInfoW(localEndpointAddresses);
                throw new InternalApiException("WSASocketW (listener)", Ws2Dll.WsaGetLastError());
            }

            ThreadPoolIoSafeHandle? listenerThreadPoolIo = null;

            try
            {
                // Socket must be bound before listening.
                int socketBindResult = Ws2Dll.Bind(
                    socketHandle: listeningSocketHandle,
                    socketAddress: localEndpointAddresses->AiAddr,
                    addressLength: (int)localEndpointAddresses->AiAddrLen);

                if (socketBindResult == Ws2Dll.SocketError)
                {
                    throw new InternalApiException("bind (listener)", Ws2Dll.WsaGetLastError());
                }

                int listenResult = Ws2Dll.Listen(
                    socketHandle: listeningSocketHandle,
                    backlog: maximumPendingConnections);

                if (listenResult == Ws2Dll.SocketError)
                {
                    throw new InternalApiException("listen", Ws2Dll.WsaGetLastError());
                }

                listenerThreadPoolIo = listeningSocketHandle.ScopedUse(rawSocketHandle =>
                    Kernel32Dll.CreateThreadpoolIo(
                        ioObject: rawSocketHandle,
                        ioCompletionCallback: _ioCompletionCallbackTrampolineDelegate,
                        context: null,
                        threadpoolCallbackEnvironment: IntPtr.Zero));

                if (listenerThreadPoolIo.IsInvalid)
                {
                    throw new InternalApiException("CreateThreadPoolIo", Kernel32Dll.GetLastError());
                }

                AddrInfoW listenerAddressInformation = *localEndpointAddresses;
                listenerAddressInformation.AiNext = null;
                listenerAddressInformation.AiAddr = IntPtr.Zero;
                listenerAddressInformation.AiCannonName = null;
                listenerAddressInformation.AiAddrLen = 0;

                // Create and return the listener object.
                return _rootScope.RegisterScopedObject(listenerScope => new WinApiRemoteConnectionsListener(
                    listeningSocketHandle,
                    listenerThreadPoolIo,
                    listenerScope,
                    listenerAddressInformation,
                    _ioCompletionCallbackTrampolineDelegate));
            }
            catch
            {
                listeningSocketHandle.Dispose();
                if (listenerThreadPoolIo is not null && !listenerThreadPoolIo.IsInvalid)
                {
                    listenerThreadPoolIo.Dispose();
                }

                throw;
            }
            finally
            {
                Ws2Dll.FreeAddrInfoW(localEndpointAddresses);
            }
        });

        protected void Dispose(bool disposing)
        {
            // Cancel any pending Connect operation.
            // Notice that we do this no matter of "disposing" value.
#if DEBUG
            ConnectExCancelledCallback(_pendingOperation, disposeCancellation: true);
#else
            ConnectExCancelledCallback(_pendingOperation);
#endif

            if(disposing) 
                _disposeSentry.MarkDisposed(() =>
            {
                // Suppress finalization since we are disposing manually.
                GC.SuppressFinalize(this);

                // Dispose the root scope, which will cascade disposal to all created connections and listeners.
                _rootScope.Dispose();

                // Dispose the sentry itself. This is safe because it does not maintain any locks while our callback runs.
                _disposeSentry.Dispose();

                // Clean up Winsock resources.
                int cleanupResult = Ws2Dll.WsaCleanup();
                if (cleanupResult == Ws2Dll.SocketError)
                {
                    throw new InternalApiException("WSACleanup", Ws2Dll.WsaGetLastError());
                }
            });
            else
            {
                // Everything else implements IDisposable.
                int cleanupResult = Ws2Dll.WsaCleanup();
                if (cleanupResult == Ws2Dll.SocketError)
                {
                    Debug.WriteLine($"[ERROR] WinApiConnectionsFactory finalization has failed: WSACleanup returned { 
                        cleanupResult 
                    }");
                }
            }
        }

        public void Dispose() => Dispose(disposing: true);

        ~WinApiConnectionsFactory() => Dispose(disposing: false);
    }
}
