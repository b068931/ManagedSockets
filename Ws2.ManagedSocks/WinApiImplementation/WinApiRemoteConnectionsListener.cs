using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

using Ws2.ManagedSocks.CompatibilityInterfaces;
using Ws2.ManagedSocks.Exceptions;
using Ws2.ManagedSocks.NativeComponents.DynamicLibraries;
using Ws2.ManagedSocks.NativeComponents.SafeHandles;
using Ws2.ManagedSocks.NativeComponents.Structures;
using Ws2.ManagedSocks.Utility;
using Ws2.ManagedSocks.WinApiImplementation.ExtendedOverlapped;
using Overlapped = Ws2.ManagedSocks.NativeComponents.Structures.Overlapped;

namespace Ws2.ManagedSocks.WinApiImplementation
{
    /// <summary>
    /// Listens for and accepts incoming remote connections using the Windows API (WinAPI) asynchronous socket model.
    /// </summary>
    /// <remarks>This class is intended for internal use as part of a remote connection infrastructure that
    /// leverages low-level Windows socket APIs. It ensures that only one accept operation is pending at a time and
    /// provides resource management and cancellation support for asynchronous accept operations. The listener
    /// must be disposed to release all associated resources. Thread safety is enforced for concurrent accept
    /// attempts.</remarks>
    /// <param name="listenerSocketHandle">The socket handle to be used for listening for incoming connections. Must be configured for AcceptEx operations
    /// its lifetime must be managed by the listener.</param>
    /// <param name="listenerThreadPoolIo">The thread pool I/O handle associated with the listener socket. Used to manage asynchronous I/O completion
    /// callbacks for accepted connections.</param>
    /// <param name="listenerScope">The scope dependency that manages the lifetime of the listener and its accepted connections. Disposing this
    /// scope will dispose the listener and all associated resources.</param>
    /// <param name="listenerAddressInfo">The address information structure used to configure the listener socket and ensure accepted connections use the
    /// correct address family and settings.</param>
    /// <param name="ioCompletionCallbackTrampoline">The I/O completion callback delegate that acts as a trampoline for thread pool I/O completion, enabling
    /// additional setup before invoking the actual completion callback.</param>
    internal class WinApiRemoteConnectionsListener(
        SocketSafeHandle listenerSocketHandle, 
        ThreadPoolIoSafeHandle listenerThreadPoolIo,
        ScopeDependency listenerScope, 
        AddrInfoW listenerAddressInfo,
        Kernel32Dll.IoCompletionCallback ioCompletionCallbackTrampoline) : IRemoteConnectionsListener
    {
        /// <summary>
        /// Represents information about current accept operation.
        /// Used for both operation completion and cancellation.
        /// </summary>
        private unsafe class PendingAcceptState
        {
            /// <summary>
            /// Socket handle for the accepted connection.
            /// </summary>
            public SocketSafeHandle AcceptedSocketHandle { get; init; } = null!;

            /// <summary>
            /// Used with setsocketopt to finish configuring the accepted socket.
            /// </summary>
            public SocketSafeHandle ListenerSocketHandle { get; init; } = null!;

            /// <summary>
            /// Used during operation cancellation to ensure that callback completes.
            /// </summary>
            public ThreadPoolIoSafeHandle ListenerThreadPoolIo { get; init; } = null!;

            /// <summary>
            /// Cancellation token for the accept operation.
            /// Generally, should be ignored if it can't be used to cancel.
            /// </summary>
            public CancellationToken CancellationToken { get; init; }

            /// <summary>
            /// Gets the registration handle for a callback associated with a cancellation token, if one was provided.
            /// Callback won't be provided if the token can't be used to cancel.
            /// </summary>
            public CancellationTokenRegistration? CancellationTokenRegistration { get; init; }

            /// <summary>
            /// Gets the task completion source used to signal when a remote connection is accepted.
            /// </summary>
            public TaskCompletionSource<IRemoteConnection> AcceptCompletionSource { get; init; } = null!;

            /// <summary>
            /// Used to accept data about local and remote addresses. While it also can be used to accept data,
            /// we don't use it for that purpose.
            /// </summary>
            public void* AcceptBuffer { get; init; } = null!;

            /// <summary>
            /// Ensures that the listener is not used after being disposed.
            /// Even inside callbacks.
            /// </summary>
            public ObjectDisposedSentry DisposeSentry { get; init; } = null!;

            /// <summary>
            /// Allows to indicate that accept operation has completed, so no other accept operation can be started.
            /// </summary>
            public MutualExclusionSentry<OperationAlreadyPendingException> MutualExclusionSentry { get; init; } = null!;

            /// <summary>
            /// Allows you to scope accepted connection's lifetime to that of the listener.
            /// </summary>
            public ScopeDependency ListenerScope { get; init; } = null!;

            /// <summary>
            /// Used to initialize accepted connection's thread pool IO completion trampoline.
            /// </summary>
            public Kernel32Dll.IoCompletionCallback IoCompletionCallbackTrampolineDelegate { get; init; } = null!;

#if DEBUG
            /// <summary>
            /// Used to provide extended logging information about accepted connections.
            /// </summary>
            public Ws2Dll.GetAcceptExSockaddrsDelegate GetAcceptExSockaddrsDelegate { get; init; } = null!;
#endif
        }

        /// <summary>
        /// Thrown on multiple concurrent AcceptConnection calls.
        /// </summary>
        private const string AcceptAlreadyPendingMessage =
            "Only one AcceptConnection operation can be pending at a time on a single listener.";

        /// <summary>
        /// Ensures that the object is not used after being disposed. 
        /// </summary>
        private readonly ObjectDisposedSentry _disposeSentry = new(nameof(WinApiRemoteConnectionsListener));

        /// <summary>
        /// Ensures that only one AcceptConnection operation is pending at a time.
        /// </summary>
        private readonly MutualExclusionSentry<OperationAlreadyPendingException> _mutualExclusionSentry = new();

        /// <summary>
        /// Scope of this listener, passed from WinApiConnectionsFactory. Belongs to the factory and will be disposed
        /// along with it.
        /// </summary>
        private readonly ScopeDependency _listenerScope = listenerScope;

        /// <summary>
        /// Passed from WinApiConnectionsFactory when creating the listener. Factory ensures that the socket is
        /// properly configured for AcceptEx operations. Its thread pool IO completion is also bound to the trampoline delegate.
        /// </summary>
        private readonly SocketSafeHandle _listenerSocketHandle = listenerSocketHandle;

        /// <summary>
        /// Passed from WinApiConnectionsFactory when creating the listener. This thread pool IO handle is
        /// associated with the listener socket, and its completion is bound to the trampoline delegate.
        /// </summary>
        private readonly ThreadPoolIoSafeHandle _listenerThreadPoolIo = listenerThreadPoolIo;

        /// <summary>
        /// Address info structure used when creating the listener socket. While not used directly by the listener,
        /// it is instead used for creating accepted connections, to ensure proper address family and other settings.
        /// </summary>
        private readonly AddrInfoW _listenerAddressInfo = listenerAddressInfo;

        /// <summary>
        /// IRemoteConnection expects to have its thread pool IO completion bound to a trampoline, which
        /// will perform additional setup before calling the actual completion callback. This delegate is
        /// actually managed by their WinApiConnectionsFactory instance.
        /// </summary>
        private readonly Kernel32Dll.IoCompletionCallback _ioCompletionCallbackTrampolineDelegate =
            ioCompletionCallbackTrampoline;

        /// <summary>
        /// Managed IoCompletionCallback delegate that will be invoked when AcceptEx operation completes.
        /// </summary>
        private readonly unsafe ManagedIoCompletionCallback _acceptCompletionCallbackDelegate =
            AcceptExCompletedCallback;

        /// <summary>
        /// AcceptEx associated with the listener socket. We may initialize it only once per instance
        /// of the listener.
        /// </summary>
        private readonly Ws2Dll.AcceptExDelegate _acceptExDelegate = 
            Ws2Dll.GetAcceptEx(listenerSocketHandle);

        /// <summary>
        /// Used to provide extended logging information about accepted connections.
        /// </summary>
        private readonly Ws2Dll.GetAcceptExSockaddrsDelegate _getAcceptExSockaddrsDelegate = 
            Ws2Dll.GetGetAcceptExSockaddrs(listenerSocketHandle);

        /// <summary>
        /// Used for synchronization between IOCP callback and operation cancellation.
        /// Only one of them can claim pending accept operation.
        /// </summary>
        private readonly PendingOperation<PendingAcceptState> _pendingOperation = new();

#if DEBUG
        private static unsafe void LogAcceptedConnection(
            void* receiveBuffer,
            Ws2Dll.GetAcceptExSockaddrsDelegate getAcceptExSockaddrsDelegate)
        {
            StringBuilder logBuilder = new();

            nint localSockaddr = IntPtr.Zero;
            int localSockaddrLength = 0;

            nint remoteSockaddr = IntPtr.Zero;
            int remoteSockaddrLength = 0;

            getAcceptExSockaddrsDelegate(
                lpOutputBuffer: receiveBuffer,
                dwReceiveDataLength: 0,
                dwLocalAddressLength: (uint)(sizeof(SockAddrStorage) + 16),
                dwRemoteAddressLength: (uint)(sizeof(SockAddrStorage) + 16),
                localSockaddr: &localSockaddr,
                localSockaddrLength: &localSockaddrLength,
                remoteSockaddr: &remoteSockaddr,
                remoteSockaddrLength: &remoteSockaddrLength);

            HostInformationStructure localHostInfo = default;
            int localNameInfoResult = Ws2Dll.GetNameInfoW(
                socketAddress: localSockaddr,
                addressLength: localSockaddrLength,
                pNodeBuffer: localHostInfo.NodeName,
                nodeBufferSize: Ws2Dll.NiMaxHost,
                pServiceBuffer: localHostInfo.ServiceName,
                serviceBufferSize: Ws2Dll.NiMaxServ,
                flags: Ws2Dll.NiNumericHost | Ws2Dll.NiNumericServ);

            if (localNameInfoResult != 0)
            {
                logBuilder.AppendLine("No information about local host available.");
                Debug.WriteLine($"[WARNING] Failed to acquire information about local host for " +
                                $"accepted connection. Error code: {
                                    Ws2Dll.WsaGetLastError()
                                }");
            }
            else
            {
                logBuilder.AppendLine($"Accepted connection local host info: " +
                                      $"{ new string(localHostInfo.NodeName) }:" +
                                      $"{ new string(localHostInfo.ServiceName) }");
            }

            HostInformationStructure remoteHostInfo = default;
            int remoteNameInfoResult = Ws2Dll.GetNameInfoW(
                socketAddress: remoteSockaddr,
                addressLength: remoteSockaddrLength,
                pNodeBuffer: remoteHostInfo.NodeName,
                nodeBufferSize: Ws2Dll.NiMaxHost,
                pServiceBuffer: remoteHostInfo.ServiceName,
                serviceBufferSize: Ws2Dll.NiMaxServ,
                flags: Ws2Dll.NiNumericHost | Ws2Dll.NiNumericServ);

            if (remoteNameInfoResult != 0)
            {
                logBuilder.AppendLine("--> No information about remote host available.");
                Debug.WriteLine($"[WARNING] Failed to acquire information about local host for " +
                                $"accepted connection. Error code: {
                                    Ws2Dll.WsaGetLastError()
                                }");
            }
            else
            {
                logBuilder.AppendLine($"--> Accepted connection remote host info: " +
                                      $"{ new string(remoteHostInfo.NodeName) }:" +
                                      $"{ new string(remoteHostInfo.ServiceName) }");
            }

            Debug.Write(logBuilder.ToString());
        }
#endif

        private static unsafe void AcceptExCompletedCallback(
            nint _,
            object? pendingAcceptState,
            OverlappedEx* extendedOverlapped,
            uint ioResult,
            nuint numberOfBytesTransferred,
            ThreadPoolIoSafeHandle nonOwningListenerThreadPoolIoSafeHandle)
        {
            Debug.Assert(
                extendedOverlapped != null, 
                message: "Unexpected null value in extendedOverlapped in completion callback.");

            PendingOperation<PendingAcceptState> operation =
                (PendingOperation<PendingAcceptState>)pendingAcceptState!;

            // Entire callback collapses into noop if we can't claim the operation.
            PendingAcceptState? connectionDescriptor = operation.TryClaimOperation();

            try
            {
                connectionDescriptor?.DisposeSentry.RunAction(() =>
                {
                    connectionDescriptor.CancellationTokenRegistration?.Dispose();
                    switch (ioResult)
                    {
                        case Kernel32Dll.ErrorSuccess:
                            int socketOptionResult =
                                connectionDescriptor.ListenerSocketHandle.ScopedUse(rawListenerHandle =>
                                {
                                    // Ensure that accepted socket is properly configured with the listener socket.
                                    // rawListenerHandle is nint, but setsocketopt expects pointer to nint.
                                    nint rawListenerHandleStack = rawListenerHandle;
                                    return Ws2Dll.SetSocketOpt(
                                        socketHandle: connectionDescriptor.AcceptedSocketHandle,
                                        level: Ws2Dll.SolSocket,
                                        optionName: Ws2Dll.SoUpdateAcceptContext,
                                        optionValue: (byte*)&rawListenerHandleStack,
                                        optionLength: sizeof(nint));
                                });

                            if (socketOptionResult == Ws2Dll.SocketError)
                            {
                                connectionDescriptor.MutualExclusionSentry.Leave(() =>
                                {
                                    connectionDescriptor.AcceptedSocketHandle.Dispose();
                                    if (!connectionDescriptor.AcceptCompletionSource.TrySetException(
                                            new InternalApiException("SetSocketOpt (AcceptEx)",
                                                Ws2Dll.WsaGetLastError())))
                                    {
                                        Debug.WriteLine($"Ran into data race when trying to set exception due to " +
                                                        $"error in setsocketopt in AcceptEx. Error code: {
                                                            Ws2Dll.WsaGetLastError()
                                                        }");
                                    }
                                });

                                break;
                            }

#if DEBUG
                            LogAcceptedConnection(
                                connectionDescriptor.AcceptBuffer,
                                connectionDescriptor.GetAcceptExSockaddrsDelegate);
#endif

                            WinApiConnectedSocket acceptedConnection =
                                connectionDescriptor.ListenerScope.RegisterScopedObject(socketScope =>
                                {
                                    ThreadPoolIoSafeHandle acceptedSocketThreadPoolIo =
                                        connectionDescriptor.AcceptedSocketHandle.ScopedUse(rawSocket =>
                                            Kernel32Dll.CreateThreadpoolIo(
                                                ioObject: rawSocket,
                                                ioCompletionCallback: connectionDescriptor
                                                    .IoCompletionCallbackTrampolineDelegate,
                                                context: null,
                                                threadpoolCallbackEnvironment: IntPtr.Zero));

                                    if (acceptedSocketThreadPoolIo.IsInvalid)
                                        connectionDescriptor.MutualExclusionSentry.Leave(() =>
                                        {
                                            if (!connectionDescriptor.AcceptCompletionSource.TrySetException(
                                                    new InternalApiException("CreateThreadPoolIo",
                                                        Kernel32Dll.GetLastError())))
                                            {
                                                Debug.WriteLine(
                                                    $"[WARNING] Ran into data race when trying to set exception in" +
                                                    $" AcceptEx callback for 'CreateThreadPoolIo'. Error code: {
                                                        Kernel32Dll.GetLastError()
                                                    }");
                                            }
                                        });

                                    return new WinApiConnectedSocket(
                                        socketHandle: connectionDescriptor.AcceptedSocketHandle,
                                        socketThreadPoolIo: acceptedSocketThreadPoolIo,
                                        socketScope: socketScope);
                                });

                            connectionDescriptor.MutualExclusionSentry.Leave(() =>
                            {
                                if (!connectionDescriptor.AcceptCompletionSource.TrySetResult(acceptedConnection))
                                {
                                    acceptedConnection.Dispose();
                                    Debug.WriteLine(
                                        "[WARNING] Ran into data race when trying to set result for socket " +
                                        "accepted connection.");
                                }
                            });

                            break;

                        case Kernel32Dll.ErrorOperationAborted:
                            connectionDescriptor.MutualExclusionSentry.Leave(() =>
                            {
                                connectionDescriptor.AcceptedSocketHandle.Dispose();
                                if (!connectionDescriptor.AcceptCompletionSource.TrySetCanceled(
                                        connectionDescriptor.CancellationToken))
                                {
                                    Debug.WriteLine("[WARNING] Ran into data race when trying to set cancellation " +
                                                    "for AcceptEx operation.");
                                }
                            });

                            break;

                        default:
                            connectionDescriptor.MutualExclusionSentry.Leave(() =>
                            {
                                connectionDescriptor.AcceptedSocketHandle.Dispose();
                                if (!connectionDescriptor.AcceptCompletionSource.TrySetException(
                                        new InternalApiException("AcceptEx", (int)ioResult)))
                                {
                                    Debug.WriteLine(
                                        "[WARNING] Ran into data race when trying to set exception for the" +
                                        "AcceptEx task.");
                                }
                            });

                            break;
                    }
                });
            }
            catch (ObjectDisposedException exception)
            {
                Debug.WriteLine($"[WARNING] Listener was disposed while executing AcceptEx callback. " +
                                $"Ensure that operation is finished before Disposing it. Exception: \n { exception }");

                connectionDescriptor?.AcceptedSocketHandle.Dispose();
            }
            finally
            {
                if (connectionDescriptor != null)
                {
                    NativeMemory.Free(connectionDescriptor.AcceptBuffer);
                }

                GCHandle managedOverlappedHandle =
                    GCHandle.FromIntPtr(extendedOverlapped->ManagedGCHandle);

                managedOverlappedHandle.Free();
                NativeMemory.Free(extendedOverlapped);
            }
        }

#if DEBUG
        private static unsafe void AcceptExCancelledCallback(
            PendingOperation<PendingAcceptState> pendingAcceptOperation,
            bool disposeCancellation)
#else
        private static unsafe void AcceptExCancelledCallback(
            PendingOperation<PendingAcceptState> pendingAcceptOperation)
#endif
        {
            PendingAcceptState? connectionDescriptor =
                pendingAcceptOperation.TryClaimOperation();

            if (connectionDescriptor == null)
            {
#if DEBUG
                Debug.WriteLineIf(!disposeCancellation,
                    message: "[NOTE] Ran into data race while trying to cancel accept operation. " +
                             "It has completed with another result. Or there is no operation.");
#endif
            }
            else
            {
#if DEBUG
                Debug.WriteLineIf(disposeCancellation,
                    message: "[WARNING] Cancelling accept operation in WinApiRemoteConnectionsListener " +
                             "Dispose function.");
#endif

                connectionDescriptor.DisposeSentry.RunAction(() =>
                {
                    int ioCancellationResult = connectionDescriptor.ListenerSocketHandle.ScopedUse(rawListenerHandle =>
                            Kernel32Dll.CancelIoEx(ioObject: rawListenerHandle, lpOverlapped: null));

                    if (ioCancellationResult == 0 &&
                        Kernel32Dll.GetLastError() != Kernel32Dll.ErrorNotFound)
                    {
                        Debug.WriteLine($"[ERROR] Failed to cancel AcceptEx operation with code { 
                            Kernel32Dll.GetLastError() 
                        }. Thread may be blocked indefinitely.");
                    }

                    Kernel32Dll.WaitForThreadpoolIoCallbacks(
                        threadpoolIo: connectionDescriptor.ListenerThreadPoolIo,
                        fCancelPendingCallbacks: 0);

                    NativeMemory.Free(connectionDescriptor.AcceptBuffer);
                    connectionDescriptor.AcceptedSocketHandle.Dispose();
                    connectionDescriptor.CancellationTokenRegistration?.Dispose();

                    connectionDescriptor.MutualExclusionSentry.Leave(() =>
                    {
                        if (!connectionDescriptor.AcceptCompletionSource.TrySetCanceled(
                                connectionDescriptor.CancellationToken))
                        {
                            Debug.WriteLine(
                                "[WARNING] Unexpected failure when cancelling asynchronous accept operation.");
                        }
                    });
                });
            }
        }

        public unsafe Task<IRemoteConnection> AcceptConnectionAsync(
            CancellationToken cancellationToken = default) =>
            _disposeSentry.RunFunc(() => 
                _mutualExclusionSentry.Enter(new OperationAlreadyPendingException(AcceptAlreadyPendingMessage), () =>
        {
            // This one is just an early exit for one special case.
            // It does not replace cancellation check after starting the operation.
            cancellationToken.ThrowIfCancellationRequested();

            // In order to use a socket with AcceptEx, it must not be connected or bound.
            SocketSafeHandle acceptedSocketHandle = Ws2Dll.WsaSocketW(
                addressFamily: _listenerAddressInfo.AiFamily,
                socketType: _listenerAddressInfo.AiSocketType,
                protocol: _listenerAddressInfo.AiProtocol,
                lpProtocolInfo: null,
                socketGroup: 0,
                dwFlags: Ws2Dll.WsaFlagOverlapped);

            if (acceptedSocketHandle.IsInvalid)
            {
                _mutualExclusionSentry.Leave(() => throw new InternalApiException(
                    "WSASocketW (accept)", 
                    Ws2Dll.WsaGetLastError()));
            }

            // Documentation for AcceptEx requires you to allocate a buffer large enough to hold both
            // local and remote addresses, plus 16 bytes each (used by transport provider).
            void* acceptBuffer = NativeMemory.AllocZeroed(
                byteCount: (nuint)(sizeof(SockAddrStorage) + 16) * 2);

            Debug.Assert(
                acceptBuffer != null,
                "Unexpected null pointer when allocating memory for local and remote addresses for AcceptEx.");

            try
            {
                PendingAcceptState pendingAcceptState = new()
                {
                    AcceptedSocketHandle = acceptedSocketHandle,
                    ListenerSocketHandle = _listenerSocketHandle,
                    ListenerThreadPoolIo = _listenerThreadPoolIo,
                    CancellationToken = cancellationToken,
#if DEBUG
                    CancellationTokenRegistration = cancellationToken.CanBeCanceled
                        ? cancellationToken.Register(() =>
                            AcceptExCancelledCallback(
                                _pendingOperation,
                                disposeCancellation: false))
                        : null,
#else
                    CancellationTokenRegistration = cancellationToken.CanBeCanceled
                        ? cancellationToken.Register(() =>
                            AcceptExCancelledCallback(_pendingOperation))
                        : null,
#endif
                    AcceptCompletionSource = new TaskCompletionSource<IRemoteConnection>(
                        TaskCreationOptions.RunContinuationsAsynchronously),
                    AcceptBuffer = acceptBuffer,
                    DisposeSentry = _disposeSentry,
                    MutualExclusionSentry = _mutualExclusionSentry,
                    ListenerScope = _listenerScope,
                    IoCompletionCallbackTrampolineDelegate = _ioCompletionCallbackTrampolineDelegate,
#if DEBUG
                    GetAcceptExSockaddrsDelegate = _getAcceptExSockaddrsDelegate
#endif
                };

                _pendingOperation.SetOperation(pendingAcceptState);
                ManagedOverlapped managedOverlapped = new()
                {
                    ManagedCompletionCallback = _acceptCompletionCallbackDelegate,
                    Context = _pendingOperation
                };

                GCHandle managedOverlappedHandle = GCHandle.Alloc(managedOverlapped);
                OverlappedEx* extendedOverlapped = (OverlappedEx*)NativeMemory.AllocZeroed(
                    byteCount: (nuint)sizeof(OverlappedEx));

                Debug.Assert(
                    extendedOverlapped != null,
                    message: "Unexpected null when trying to allocate memory for OverlappedEx structure.");

                extendedOverlapped->ManagedGCHandle = GCHandle.ToIntPtr(managedOverlappedHandle);
                Kernel32Dll.StartThreadpoolIo(_listenerThreadPoolIo);

                // Allocating bytesReceived on heap to avoid error about lambdas getting address of values on stack.
                uint* bytesReceived = (uint*)NativeMemory.AllocZeroed(sizeof(uint));
                int acceptExResult = _listenerSocketHandle.ScopedUse(rawListener => 
                    acceptedSocketHandle.ScopedUse(rawAccepted => _acceptExDelegate(
                    listenSocketHandle: rawListener,
                    acceptSocketHandle: rawAccepted,
                    lpOutputBuffer: acceptBuffer,
                    dwReceiveDataLength: 0,
                    dwLocalAddressLength: (uint)(sizeof(SockAddrStorage) + 16),
                    dwRemoteAddressLength: (uint)(sizeof(SockAddrStorage) + 16),
                    lpdwBytesReceived: bytesReceived,
                    lpOverlapped: (Overlapped*)extendedOverlapped)
                ));

                // Instantly discard bytesReceived, as we don't use it for anything.
                NativeMemory.Free(bytesReceived);
                if (acceptExResult == 0 && Ws2Dll.WsaGetLastError() != Kernel32Dll.ErrorIoPending)
                {
                    PendingAcceptState? pendingOperation = 
                        _pendingOperation.TryClaimOperation();

                    pendingOperation?.CancellationTokenRegistration?.Dispose();
                    if (pendingOperation is null)
                    {
                        Debug.WriteLine("[WARNING] Unexpected null value for pending operation " +
                                        "while trying to cancel it.");
                    }

                    Kernel32Dll.CancelThreadpoolIo(_listenerThreadPoolIo);

                    NativeMemory.Free(extendedOverlapped);
                    managedOverlappedHandle.Free();

                    throw new InternalApiException("AcceptEx", Ws2Dll.WsaGetLastError());
                }

                if (acceptExResult != 0)
                {
                    Debug.WriteLine("[NOTE] AcceptEx completed synchronously. If you never see " +
                                    "asynchronous operation completion, then IOCP callback was never called.");
                }

                // Perform additional check for cancellation after starting the operation.
                // We must do this because operation might have gotten cancelled after we registered
                // the callback, but before we set pending operation object (this will cause cancellation
                // callback to noop, as there is no operation to cancel).
                if (cancellationToken.IsCancellationRequested)
                {
                    // It is safe to call cancellation callback multiple times.
                    // We call cancellation callback after starting overlapped IO so that
                    // its completion callback could properly finish resource cleanup.
                    Debug.WriteLine("[NOTE] AcceptEx operation was cancelled during" +
                                    " operation set up.");

                    // This will call mutual exclusion sentry leave. It is safe to call that
                    // method inside enter function because Leave only checks whether we entered or not,
                    // it does not verify Enter callback completion. And it does not need to. We just
                    // need to ensure that we don't interact with any protected resources after Leave is called.
#if DEBUG
                    AcceptExCancelledCallback(_pendingOperation, disposeCancellation: false);
#else
                    AcceptExCancelledCallback(_pendingOperation);
#endif
                }

                // Even if operation got cancelled with the previous check,
                // this would still work, because CompletionSource is managed, so it will
                // still exist at this point, even though other resources have been cleaned up.
                // This would just return a cancelled task.
                return pendingAcceptState.AcceptCompletionSource.Task;
            }
            catch
            {
                _mutualExclusionSentry.Leave(() =>
                {
                    acceptedSocketHandle.Dispose();
                    NativeMemory.Free(acceptBuffer);
                });

                throw;
            }
        }));

        public void Dispose()
        {
#if DEBUG
            AcceptExCancelledCallback(_pendingOperation, disposeCancellation: true);
#else
            AcceptExCancelledCallback(_pendingOperation);
#endif

            _disposeSentry.MarkDisposed(() =>
            {
                _listenerScope.Dispose();
                _listenerSocketHandle.Dispose();
                _listenerThreadPoolIo.Dispose();
                _disposeSentry.Dispose();
            });
        }
    }
}
