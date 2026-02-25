using System.Buffers;
using System.Diagnostics;
using System.Runtime.InteropServices;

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
    /// Represents a connected socket using the Windows Sockets API (Winsock) with asynchronous operations.
    /// Allows only one pending send or receive operation at any given time. Disposing listener or factory that
    /// created this connection before disposing all of its connections will result in these connections being
    /// disposed as well.
    /// </summary>
    /// <remarks>This object manages the lifecycle of a connected socket and its associated resources.
    /// Destroying it while operations are pending will result in operation cancellation. All instances of
    /// these objects must be deleted prior to Disposing associated listener or factory.</remarks>
    /// <param name="socketHandle">Handle to the socket.</param>
    /// <param name="socketThreadPoolIo">Thread pool IO handle associated with the socket.</param>
    /// <param name="socketScope">Scope dependency for managing the socket's lifetime.</param>
    internal class WinApiConnectedSocket(
        SocketSafeHandle socketHandle,
        ThreadPoolIoSafeHandle socketThreadPoolIo,
        ScopeDependency socketScope) : IRemoteConnection
    {
        /// <summary>
        /// Represents information only about current receive operation.
        /// Used for both operation completion and cancellation.
        /// </summary>
        private class PendingReceiveState
        {
            /// <summary>
            /// The socket handle on which the send or receive operation is pending.
            /// Used during send or receive continuations.
            /// </summary>
            public SocketSafeHandle SocketHandle { get; init; } = null!;

            /// <summary>
            /// Threadpool IO handle associated with the socket. Used to both start continuations
            /// and ensure proper cancellation of the pending operation.
            /// </summary>
            public ThreadPoolIoSafeHandle SocketThreadPoolIo { get; init; } = null!;

            /// <summary>
            /// Cancellation token associated with the pending operation.
            /// </summary>
            public CancellationToken CancellationToken { get; init; }

            /// <summary>
            /// Registration for the operation cancellation callback associated with the pending operation.
            /// May be null if cancellation token can't be used to cancel.
            /// </summary>
            public CancellationTokenRegistration? CancellationTokenRegistration { get; init; }

            /// <summary>
            /// Completion source associated with the pending operation. Notice that it returns generic
            /// object. It gets converted to the appropriate type during continuation set in ReceiveObjectAsync.
            /// </summary>
            public TaskCompletionSource<Memory<byte>> CompletionSource { get; init; } = null!;

            /// <summary>
            /// Ensures that the socket is not disposed while the operation is pending.
            /// Or prevents the operation from continuing if the socket got disposed.
            /// </summary>
            public ObjectDisposedSentry DisposeSentry { get; init; } = null!;

            /// <summary>
            /// Ensures that only one send or receive operation is pending on the socket at any given time.
            /// Allows callback to specify when the operation is no longer pending.
            /// </summary>
            public MutualExclusionSentry<OperationAlreadyPendingException> MutualExclusionSentry { get; init; } = null!;

            /// <summary>
            /// Stores partially or fully received data for the operation.
            /// </summary>
            public Memory<byte> ReceiveBuffer { get; init; } = null!;

            /// <summary>
            /// Ensures that buffer can't be moved during WSARecv. Changes once when message header is received.
            /// Message header contains the message start, the length of the object tag, the length of the object.
            /// </summary>
            public MemoryHandle ReceiveBufferPin { get; init; }
        }

        /// <summary>
        /// Represents information only about current send operation.
        /// Used for both operation completion and cancellation.
        /// </summary>
        private class PendingSendState
        {
            /// <summary>
            /// The socket handle on which the send or receive operation is pending.
            /// Used during send or receive continuations.
            /// </summary>
            public SocketSafeHandle SocketHandle { get; init; } = null!;

            /// <summary>
            /// Threadpool IO handle associated with the socket. Used to both start continuations
            /// and ensure proper cancellation of the pending operation.
            /// </summary>
            public ThreadPoolIoSafeHandle SocketThreadPoolIo { get; init; } = null!;

            /// <summary>
            /// Cancellation token associated with the pending operation.
            /// </summary>
            public CancellationToken CancellationToken { get; init; }

            /// <summary>
            /// Registration for the operation cancellation callback associated with the pending operation.
            /// May be null if cancellation token can't be used to cancel.
            /// </summary>
            public CancellationTokenRegistration? CancellationTokenRegistration { get; init; }

            /// <summary>
            /// Completion source associated with the pending operation. Notice that it returns generic
            /// object. It gets converted to the appropriate type during continuation set in ReceiveObjectAsync.
            /// </summary>
            public TaskCompletionSource CompletionSource { get; init; } = null!;

            /// <summary>
            /// Ensures that the socket is not disposed while the operation is pending.
            /// Or prevents the operation from continuing if the socket got disposed.
            /// </summary>
            public ObjectDisposedSentry DisposeSentry { get; init; } = null!;

            /// <summary>
            /// Ensures that only one send or receive operation is pending on the socket at any given time.
            /// Allows callback to specify when the operation is no longer pending.
            /// </summary>
            public MutualExclusionSentry<OperationAlreadyPendingException> MutualExclusionSentry { get; init; } = null!;

            /// <summary>
            /// Gets or sets the buffer containing data to be sent over the connection.
            /// Won't change between partial operations.
            /// </summary>
            public Memory<byte> SendBuffer { get; init; } = null!;

            /// <summary>
            /// Ensures that send buffer can't be moved during WSASend. Won't change between partial
            /// operations.
            /// </summary>
            public MemoryHandle SendBufferPin { get; init; }

            /// <summary>
            /// Current position in the buffer. Will change as soon as each partial operation
            /// completes.
            /// </summary>
            public int BufferPosition { get; set; }
        }

        /// <summary>
        /// An internal structure for managing the state and synchronization of a pending send or receive
        /// operation, including support for coordinated cancellation and continuation handling.
        /// </summary>
        private class ExtendedPendingOperation
        {
            /// <summary>
            /// Used to synchronize operation cancellation with the possibility that send or receive operations
            /// may complete partially (requiring continuation) after cancellation has been requested. Ensures that either
            /// new operation starts or the continuation does not start, seeing that operation was cancelled.
            /// </summary>
            public readonly SemaphoreSlim OperationContinuationSemaphore = new(initialCount: 1, maxCount: 1);

            /// <summary>
            /// Pending operation that can be either send or receive. SendReceiveCompletionCallbackTrampoline
            /// decides between WsaSendCompletedCallback or WsaRecvCompletedCallback by checking which field is
            /// set to non-null value. If it sees that operation has been claimed by someone else, then assumes that
            /// operation has been cancelled.
            /// </summary>
            public readonly PendingOperation<SendReceiveOperationUnion> PendingOperation = new();
        }

        /// <summary>
        /// Represents either send or receive operation. Only one field may have
        /// non-null value set.
        /// </summary>
        private class SendReceiveOperationUnion
        {
            public PendingSendState? SendOperation { get; init; }
            public PendingReceiveState? ReceiveOperation { get; init; }
        }

        private const string SendReceiveAlreadyPendingErrorMessage = 
            "A send or receive operation is already pending on this socket.";

        /// <summary>
        /// Socket handle received from the connection factory.
        /// </summary>
        private readonly SocketSafeHandle _socketHandle = socketHandle;

        /// <summary>
        /// Socket's associated ThreadPool IO handle, also received from the factory.
        /// </summary>
        private readonly ThreadPoolIoSafeHandle _socketThreadPoolIo = socketThreadPoolIo;

        /// <summary>
        /// Socket's scope dependency, nested scope of its connections factory.
        /// </summary>
        private readonly ScopeDependency _socketScope = socketScope;

        /// <summary>
        /// Dispose sentry that will help manage scope and internal resources.
        /// </summary>
        private readonly ObjectDisposedSentry _disposeSentry = new(nameof(WinApiConnectedSocket));

        /// <summary>
        /// Ensures that only one pending send or receive operation is active at any given time.
        /// </summary>
        private readonly MutualExclusionSentry<OperationAlreadyPendingException> _mutualExclusionSentry = new();

        /// <summary>
        /// Manages additional logic associated with both send and receive operations.
        /// </summary>
        private readonly unsafe ManagedIoCompletionCallback _sendReceiveCompletionCallbackDelegate =
            SendReceiveCompletedCallbackTrampoline;

        /// <summary>
        /// Combines both continuation synchronization and operation claiming logic.
        /// </summary>
        private readonly ExtendedPendingOperation _pendingOperation = new();

        private static unsafe bool WsaSendCompletedCallback(
            PendingSendState sendState,
            OverlappedEx* extendedOverlapped,
            uint ioResult,
            nuint numberOfBytesTransferred) =>
            sendState.DisposeSentry.RunFunc(() =>
            {
                int newBufferPosition;
                checked
                {
                    newBufferPosition = sendState.BufferPosition + (int)numberOfBytesTransferred;
                }

                Debug.Assert(
                    newBufferPosition <= sendState.SendBuffer.Length,
                    message: "New buffer position can't be bigger than the buffer length.");

                // Unpin buffer when we either have an error or have sent everything.
                if (ioResult != Kernel32Dll.ErrorSuccess || 
                    (newBufferPosition == sendState.SendBuffer.Length && ioResult == Kernel32Dll.ErrorSuccess))
                {
                    // Buffer itself will be claimed by GC.
                    sendState.SendBufferPin.Dispose();
                    sendState.CancellationTokenRegistration?.Dispose();
                }

                if (newBufferPosition == sendState.SendBuffer.Length && ioResult == Kernel32Dll.ErrorSuccess) {
                    sendState.MutualExclusionSentry.Leave(() =>
                    {
                        if (!sendState.CompletionSource.TrySetResult())
                        {
                            Debug.WriteLine("[WARNING] Data race when trying to set send operation completion. " +
                                            "Task has finished with another result.");
                        }
                    });

                    return false;
                }

                // Successfully sent only part of the buffer. Need to continue.
                if (ioResult == Kernel32Dll.ErrorSuccess)
                {
                    // Partial send occurred. Need to continue sending.
                    sendState.BufferPosition = newBufferPosition;

                    // Reset overlapped structure for continuation.
                    // We are going to reuse it.
                    extendedOverlapped->NativeOverlapped = default;

                    // Transport providers are required to save WsaBuf structures if the
                    // operation is going to be completed in an overlapped manner.
                    WsaBuf newSendBuffer = new()
                    {
                        len = (uint)(sendState.SendBuffer.Length - sendState.BufferPosition),
                        buf = (byte*)sendState.SendBufferPin.Pointer + sendState.BufferPosition
                    };

                    Kernel32Dll.StartThreadpoolIo(sendState.SocketThreadPoolIo);
                    int sendResult = Ws2Dll.WsaSend(
                        socketHandle: sendState.SocketHandle,
                        lpBuffers: &newSendBuffer,
                        dwBufferCount: 1,
                        lpNumberOfBytesSent: null,
                        dwFlags: 0,
                        lpOverlapped: (Overlapped*)extendedOverlapped,
                        lpCompletionRoutine: null);

                    // Call did not complete successfully.
                    if (sendResult == Ws2Dll.SocketError &&
                        Ws2Dll.WsaGetLastError() != Kernel32Dll.ErrorIoPending)
                    {
                        Kernel32Dll.CancelThreadpoolIo(sendState.SocketThreadPoolIo);

                        // Overlapped structure will be disposed by the trampoline.
                        // Buffer will be freed by GC.
                        sendState.SendBufferPin.Dispose();
                        sendState.CancellationTokenRegistration?.Dispose();
                        sendState.MutualExclusionSentry.Leave(() =>
                        {
                            if (!sendState.CompletionSource.TrySetException(
                                    new InternalApiException("WSASend", Ws2Dll.WsaGetLastError())))
                            {
                                Debug.WriteLine("[WARNING] Data race when trying to set exception result " +
                                                "for the send operation completion.");
                            }
                        });

                        return false;
                    }

                    if (sendResult == 0)
                    {
                        Debug.WriteLine("[NOTE] WSASend has completed synchronously. If the Task never " +
                                        "completes, then IOCP callback was never called.");
                    }

                    return true;
                }

                // Otherwise an error occurred during send.
                sendState.MutualExclusionSentry.Leave(() =>
                {
                    switch (ioResult)
                    {
                        case Ws2Dll.WsaEConnReset:
                            if (!sendState.CompletionSource.TrySetException(
                                    new ConnectionResetException("Connection reset by the remote host.")))
                            {
                                Debug.WriteLine("[WARNING] Data race when trying to set connection reset error " +
                                                "during WSASend completion (Remote).");
                            }

                            break;

                        case Ws2Dll.WsaEConnAborted:
                            if (!sendState.CompletionSource.TrySetException(
                                    new ConnectionResetException("Connection reset by the local host.")))
                            {
                                Debug.WriteLine("[WARNING] Data race when trying to set connection reset error " +
                                                "during WSARecv completion (Local).");
                            }

                            break;

                        case Kernel32Dll.ErrorOperationAborted:
                            if (!sendState.CompletionSource.TrySetCanceled(
                                    sendState.CancellationToken))
                            {
                                Debug.WriteLine("[WARNING] Data race when trying to set operation cancel " +
                                                "during WSASend completion.");
                            }

                            break;

                        default:
                            if (!sendState.CompletionSource.TrySetException(
                                    new InternalApiException("WSASend", (int)ioResult)))
                            {
                                Debug.WriteLine("[WARNING] Data race when trying to set operation failure " +
                                                "in WSASend completion callback.");
                            }

                            break;
                    }
                });

                return false;
            });

        private static bool WsaRecvCompletedCallback(
            PendingReceiveState receiveState,
            uint ioResult,
            nuint numberOfBytesTransferred) =>
            receiveState.DisposeSentry.RunFunc(() =>
            {
                Debug.Assert(
                    (int)numberOfBytesTransferred <= receiveState.ReceiveBuffer.Length,
                    message: "Cannot receive more bytes than the specified buffer size.");

                // System is not using our buffer anymore.
                // GC can move it again. We won't pass it to other system calls here.
                receiveState.ReceiveBufferPin.Dispose();
                receiveState.CancellationTokenRegistration?.Dispose();

                switch (ioResult)
                {
                    case Kernel32Dll.ErrorSuccess:
                        if (numberOfBytesTransferred == 0)
                        {
                            receiveState.MutualExclusionSentry.Leave(() =>
                            {
                                // Zero-byte receive indicates connection has been closed.
                                if (!receiveState.CompletionSource.TrySetException(
                                        new ConnectionResetException("Connection closed by remote host.")))
                                {
                                    Debug.WriteLine("[WARNING] Data race when trying to set connection reset error " +
                                                    "during WSARecv completion.");
                                }
                            });

                            break;
                        }

                        Memory<byte> resultBuffer;
                        if ((int)numberOfBytesTransferred < receiveState.ReceiveBuffer.Length)
                        {
                            // Create a smaller buffer if less bytes were received.
                            resultBuffer = new Memory<byte>(array: new byte[numberOfBytesTransferred]);
                            receiveState.ReceiveBuffer
                                .Slice(0, (int)numberOfBytesTransferred)
                                .CopyTo(resultBuffer);
                        }
                        else
                        {
                            resultBuffer = receiveState.ReceiveBuffer;
                        }

                        receiveState.MutualExclusionSentry.Leave(() =>
                        {
                            if (!receiveState.CompletionSource.TrySetResult(resultBuffer))
                            {
                                Debug.WriteLine("[WARNING] Data race when trying to set operation success " +
                                                "during WSARecv completion.");
                            }
                        });

                        break;

                    case Ws2Dll.WsaEConnReset:
                        receiveState.MutualExclusionSentry.Leave(() =>
                        {
                            if (!receiveState.CompletionSource.TrySetException(
                                    new ConnectionResetException("Connection reset by the remote host.")))
                            {
                                Debug.WriteLine("[WARNING] Data race when trying to set connection reset error " +
                                                "during WSARecv completion (Remote).");
                            }
                        });

                        break;

                    case Ws2Dll.WsaEConnAborted:
                        receiveState.MutualExclusionSentry.Leave(() =>
                        {
                            if (!receiveState.CompletionSource.TrySetException(
                                    new ConnectionResetException("Connection reset by the local host.")))
                            {
                                Debug.WriteLine("[WARNING] Data race when trying to set connection reset error " +
                                                "during WSARecv completion (Local).");
                            }
                        });

                        break;

                    case Kernel32Dll.ErrorOperationAborted:
                        receiveState.MutualExclusionSentry.Leave(() =>
                        {
                            if (!receiveState.CompletionSource.TrySetCanceled(
                                    receiveState.CancellationToken))
                            {
                                Debug.WriteLine("[WARNING] Data race when trying to set operation canceled " +
                                                "during WSARecv completion.");
                            }
                        });

                        break;

                    default:
                        receiveState.MutualExclusionSentry.Leave(() =>
                        {
                            if (!receiveState.CompletionSource.TrySetException(
                                    new InternalApiException("WSARecv", (int)ioResult)))
                            {
                                Debug.WriteLine("[WARNING] Data race when trying to set internal API error " +
                                                "during WSARecv completion.");
                            }
                        });

                        break;
                }

                // Receive will never run continuations.
                // It can only receive a maximum number of bytes.
                return false;
            });

        private static unsafe void SendReceiveCompletedCallbackTrampoline(
            nint _,
            object? pendingState,
            OverlappedEx* extendedOverlapped,
            uint ioResult,
            nuint numberOfBytesTransferred,
            ThreadPoolIoSafeHandle nonOwningSocketThreadPoolIoSafeHandle)
        {
            Debug.Assert(
                extendedOverlapped != null, 
                message: "Unexpected null value in extendedOverlapped in completion callback.");

            ExtendedPendingOperation operation =
                (ExtendedPendingOperation)pendingState!;

            // Ensure that operation can't be cancelled while we are scheduling a continuation.
            // If the continuation starts running while we are still holding this semaphore, then
            // it will wait also wait here. If it also gets cancelled, then only one will win.
            operation.OperationContinuationSemaphore.Wait();

            // Union which contains either send or receive state. Now decide which one it really is.
            // Null means that it was claimed by cancel operation.
            SendReceiveOperationUnion? operationUnion = operation.PendingOperation.TryClaimOperation();

            try
            {
                if (operationUnion == null)
                {
                    // Operation was claimed by cancel. Free overlapped resources.
                    GCHandle managedOverlappedHandle =
                        GCHandle.FromIntPtr(extendedOverlapped->ManagedGCHandle);

                    managedOverlappedHandle.Free();
                    NativeMemory.Free(extendedOverlapped);

                    if (ioResult != Kernel32Dll.ErrorSuccess &&
                        ioResult != Kernel32Dll.ErrorOperationAborted)
                    {
                        Debug.WriteLine($"[ERROR] Overlapped send or receive operation has failed after it was" +
                                        $" cancelled. Error code: { ioResult }. Bytes transferred: { numberOfBytesTransferred }");
                    }
                }
                else
                {
                    // Determines whether send or receive operation needs another continuation.
                    bool needsContinuation;

                    if (operationUnion.ReceiveOperation != null)
                    {
                        Debug.Assert(
                            operationUnion.SendOperation == null,
                            message: "Unexpected non-null value for SendOperation when ReceiveOperation is also non-null.");

                        needsContinuation = WsaRecvCompletedCallback(
                            receiveState: operationUnion.ReceiveOperation,
                            ioResult: ioResult,
                            numberOfBytesTransferred: numberOfBytesTransferred);
                    }
                    else if (operationUnion.SendOperation != null)
                    {
                        Debug.Assert(
                            operationUnion.ReceiveOperation == null,
                            message: "Unexpected non-null value for ReceiveOperation when SendOperation is also non-null.");

                        needsContinuation = WsaSendCompletedCallback(
                            sendState: operationUnion.SendOperation,
                            extendedOverlapped: extendedOverlapped,
                            ioResult: ioResult,
                            numberOfBytesTransferred: numberOfBytesTransferred);
                    }
                    else
                    {
                        throw new InvalidOperationException("Both send and receive operations are null in the union.");
                    }

                    // We reuse overlapped structures for continuations.
                    if (needsContinuation)
                    {
                        operation.PendingOperation.SetOperation(operationUnion);
                    }
                    else
                    {
                        GCHandle managedOverlappedHandle =
                            GCHandle.FromIntPtr(extendedOverlapped->ManagedGCHandle);

                        managedOverlappedHandle.Free();
                        NativeMemory.Free(extendedOverlapped);
                    }
                }
            }
            catch (ObjectDisposedException exception)
            {
                Debug.WriteLine($"[ERROR] Could not complete send or receive operation because connection " +
                                $"got Disposed. Error message: \n { exception }");

                GCHandle managedOverlappedHandle =
                    GCHandle.FromIntPtr(extendedOverlapped->ManagedGCHandle);

                managedOverlappedHandle.Free();
                NativeMemory.Free(extendedOverlapped);
            }
            finally
            {
                operation.OperationContinuationSemaphore.Release();
            }
        }

#if DEBUG
        private static unsafe void SendReceiveCancelledCallback(
            ExtendedPendingOperation operation,
            bool disposeCancellation)
#else
        private static unsafe void SendReceiveCancelledCallback(
            ExtendedPendingOperation operation)
#endif
        {
            // Ensure that no continuation is running or going to run, while
            // we are trying to claim the pending operation.
            operation.OperationContinuationSemaphore.Wait();

            SendReceiveOperationUnion? operationUnion =
                operation.PendingOperation.TryClaimOperation();

            operation.OperationContinuationSemaphore.Release();
            if (operationUnion == null)
            {
#if DEBUG
                Debug.WriteLineIf(!disposeCancellation,
                    message: "[NOTE] Ran into data race while trying to cancel pending send or " +
                             "receive operation. Either it has already completed or there is no " +
                             "pending operation.");
#endif
            }
            else
            {
#if DEBUG
                Debug.WriteLineIf(disposeCancellation,
                    message: "[WARNING] Cancelling pending send or receive operation due to " +
                             "WinApiConnectedSocket object disposal.");
#endif

                ObjectDisposedSentry disposeSentry;
                MutualExclusionSentry<OperationAlreadyPendingException> mutualExclusionSentry;
                ThreadPoolIoSafeHandle socketThreadPoolIo;
                SocketSafeHandle socketHandle;
                CancellationTokenRegistration? cancellationTokenRegistration;
                MemoryHandle bufferPin;

                if (operationUnion.ReceiveOperation != null)
                {
                    disposeSentry = operationUnion.ReceiveOperation.DisposeSentry;
                    mutualExclusionSentry = operationUnion.ReceiveOperation.MutualExclusionSentry;
                    socketThreadPoolIo = operationUnion.ReceiveOperation.SocketThreadPoolIo;
                    socketHandle = operationUnion.ReceiveOperation.SocketHandle;
                    cancellationTokenRegistration = operationUnion.ReceiveOperation.CancellationTokenRegistration;
                    bufferPin = operationUnion.ReceiveOperation.ReceiveBufferPin;

                    Debug.Assert(
                        operationUnion.SendOperation == null,
                        message: "Unexpected non-null value for SendOperation when ReceiveOperation is also non-null.");
                }
                else if (operationUnion.SendOperation != null)
                {
                    disposeSentry = operationUnion.SendOperation.DisposeSentry;
                    mutualExclusionSentry = operationUnion.SendOperation.MutualExclusionSentry;
                    socketThreadPoolIo = operationUnion.SendOperation.SocketThreadPoolIo;
                    socketHandle = operationUnion.SendOperation.SocketHandle;
                    cancellationTokenRegistration = operationUnion.SendOperation.CancellationTokenRegistration;
                    bufferPin = operationUnion.SendOperation.SendBufferPin;

                    Debug.Assert(
                        operationUnion.ReceiveOperation == null,
                        message: "Unexpected non-null value for ReceiveOperation when SendOperation is also non-null.");
                }
                else
                {
                    throw new InvalidOperationException("Both send and receive operations are null in the union.");
                }

                disposeSentry.RunAction(() => 
                {
                    int ioCancellationResult = socketHandle.ScopedUse(rawSocketHandle =>
                        Kernel32Dll.CancelIoEx(ioObject: rawSocketHandle, lpOverlapped: null));

                    if (ioCancellationResult == 0 &&
                        Kernel32Dll.GetLastError() != Kernel32Dll.ErrorNotFound)
                    {
                        Debug.WriteLine($"[ERROR] Failed to cancel send or receive operation with " +
                                        $"error code { 
                                            Kernel32Dll.GetLastError()
                                        }. Thread may be blocked indefinitely.");
                    }

                    Kernel32Dll.WaitForThreadpoolIoCallbacks(
                        threadpoolIo: socketThreadPoolIo,
                        fCancelPendingCallbacks: 0);

                    bufferPin.Dispose();
                    cancellationTokenRegistration?.Dispose();

                    mutualExclusionSentry.Leave(() =>
                    {
                        bool result = false;
                        if (operationUnion.ReceiveOperation != null)
                        {
                            result = operationUnion.ReceiveOperation.CompletionSource.TrySetCanceled(
                                operationUnion.ReceiveOperation.CancellationToken);
                        }
                        else if (operationUnion.SendOperation != null)
                        {
                            result = operationUnion.SendOperation.CompletionSource.TrySetCanceled(
                                operationUnion.SendOperation.CancellationToken);
                        }

                        if (!result)
                        {
                            Debug.WriteLine("[WARNING] Data race while trying to cancel pending send or receive " +
                                            "operation. It has completed with another result.");
                        }
                    });
                });
            }
        }

        public unsafe Task SendAsync(Memory<byte> bytes, CancellationToken cancellationToken = default) =>
            _disposeSentry.RunFunc(() =>
                _mutualExclusionSentry.Enter(new OperationAlreadyPendingException(SendReceiveAlreadyPendingErrorMessage), () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (bytes.Length == 0)
                {
                    throw new InvalidOperationException("SendAsync: Cannot send empty array.");
                }

                SendReceiveOperationUnion operationUnion = new()
                {
                    SendOperation = new PendingSendState
                    {
                        SocketHandle = _socketHandle,
                        SocketThreadPoolIo = _socketThreadPoolIo,
                        CancellationToken = cancellationToken,
                        CompletionSource = new TaskCompletionSource(
                            TaskCreationOptions.RunContinuationsAsynchronously),
#if DEBUG
                        CancellationTokenRegistration = cancellationToken.CanBeCanceled
                            ? cancellationToken.Register(() =>
                                SendReceiveCancelledCallback(
                                    _pendingOperation,
                                    disposeCancellation: false))
                            : null,
#else
                        CancellationTokenRegistration = cancellationToken.CanBeCanceled
                            ? cancellationToken.Register(() =>
                                SendReceiveCancelledCallback(_pendingOperation))
                            : null,
#endif
                        DisposeSentry = _disposeSentry,
                        MutualExclusionSentry = _mutualExclusionSentry,
                        SendBuffer = bytes,
                        SendBufferPin = bytes.Pin(),
                        BufferPosition = 0
                    },
                    ReceiveOperation = null
                };

                _pendingOperation.PendingOperation.SetOperation(operationUnion);
                ManagedOverlapped managedOverlapped = new()
                {
                    ManagedCompletionCallback = _sendReceiveCompletionCallbackDelegate,
                    Context = _pendingOperation
                };

                GCHandle managedOverlappedHandle = GCHandle.Alloc(managedOverlapped);
                OverlappedEx* extendedOverlapped = (OverlappedEx*)NativeMemory.AllocZeroed(
                    byteCount: (nuint)sizeof(OverlappedEx));

                Debug.Assert(
                    extendedOverlapped != null,
                    message: "Unexpected null when trying to allocate memory for OverlappedEx structure.");

                extendedOverlapped->ManagedGCHandle = GCHandle.ToIntPtr(managedOverlappedHandle);
                Kernel32Dll.StartThreadpoolIo(_socketThreadPoolIo);

                // Transport providers are required to save WsaBuf structures if the
                // operation is going to be completed in an overlapped manner.
                WsaBuf sendBuffer = new()
                {
                    len = (uint)bytes.Length,
                    buf = (byte*)operationUnion.SendOperation.SendBufferPin.Pointer
                };

                int sendResult = Ws2Dll.WsaSend(
                    socketHandle: _socketHandle,
                    lpBuffers: &sendBuffer,
                    dwBufferCount: 1,
                    lpNumberOfBytesSent: null,
                    dwFlags: 0,
                    lpOverlapped: (Overlapped*)extendedOverlapped,
                    lpCompletionRoutine: null);

                if (sendResult == Ws2Dll.SocketError && Ws2Dll.WsaGetLastError() != Kernel32Dll.ErrorIoPending)
                {
                    SendReceiveOperationUnion? pendingOperation =
                        _pendingOperation.PendingOperation.TryClaimOperation();

                    Kernel32Dll.CancelThreadpoolIo(_socketThreadPoolIo);
                    _mutualExclusionSentry.Leave(() =>
                    {
                        pendingOperation?.SendOperation?.SendBufferPin.Dispose();
                        pendingOperation?.SendOperation?.CancellationTokenRegistration?.Dispose();

                        if (pendingOperation?.SendOperation is null)
                        {
                            Debug.WriteLine(
                                "[WARNING] Unexpected null value when trying to claim pending send operation " +
                                "after failed WSASend call.");
                        }

                        NativeMemory.Free(extendedOverlapped);
                        managedOverlappedHandle.Free();
                    });

                    throw Ws2Dll.WsaGetLastError() switch
                    {
                        Ws2Dll.WsaEConnAborted => new ConnectionResetException(
                            "Connection reset by the local host."),
                        Ws2Dll.WsaEConnReset =>
                            new ConnectionResetException("Connection reset by the remote host."),
                        _ => new InternalApiException("WSASend", Ws2Dll.WsaGetLastError())
                    };
                }

                if (sendResult == 0)
                {
                    Debug.WriteLine("[NOTE] WSASend has completed synchronously. If you never see Task " +
                                    "completion, then IOCP callback was never called.");
                }

                // See WSARecv function for additional comments.
                if (cancellationToken.IsCancellationRequested)
                {
                    Debug.WriteLine("[NOTE] WSASend operation got cancelled " +
                                    "during its set up process.");

#if DEBUG
                    SendReceiveCancelledCallback(_pendingOperation, disposeCancellation: false);
#else
                    SendReceiveCancelledCallback(_pendingOperation);
#endif
                }

                return operationUnion.SendOperation.CompletionSource.Task;
            }));

        public unsafe Task<Memory<byte>> ReceiveAsync(int count, CancellationToken cancellationToken = default) =>
            _disposeSentry.RunFunc(() =>
                _mutualExclusionSentry.Enter(new OperationAlreadyPendingException(SendReceiveAlreadyPendingErrorMessage), () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                ArgumentOutOfRangeException.ThrowIfLessThan(value: count, other: 1);

                Memory<byte> receiveBuffer = new Memory<byte>(
                    array: new byte[count]);

                SendReceiveOperationUnion operationUnion = new()
                {
                    ReceiveOperation = new PendingReceiveState
                    {
                        SocketHandle = _socketHandle,
                        SocketThreadPoolIo = _socketThreadPoolIo,
                        CancellationToken = cancellationToken,
                        CompletionSource = new TaskCompletionSource<Memory<byte>>(
                            TaskCreationOptions.RunContinuationsAsynchronously),
#if DEBUG
                        CancellationTokenRegistration = cancellationToken.CanBeCanceled
                            ? cancellationToken.Register(() =>
                                SendReceiveCancelledCallback(
                                    _pendingOperation,
                                    disposeCancellation: false))
                            : null,
#else
                        CancellationTokenRegistration = cancellationToken.CanBeCanceled
                            ? cancellationToken.Register(() =>
                                SendReceiveCancelledCallback(_pendingOperation))
                            : null,
#endif
                        DisposeSentry = _disposeSentry,
                        MutualExclusionSentry = _mutualExclusionSentry,
                        ReceiveBuffer = receiveBuffer,
                        ReceiveBufferPin = receiveBuffer.Pin()
                    },
                    SendOperation = null
                };

                _pendingOperation.PendingOperation.SetOperation(operationUnion);
                ManagedOverlapped managedOverlapped = new()
                {
                    ManagedCompletionCallback = _sendReceiveCompletionCallbackDelegate,
                    Context = _pendingOperation
                };

                GCHandle managedOverlappedHandle = GCHandle.Alloc(managedOverlapped);
                OverlappedEx* extendedOverlapped = (OverlappedEx*)NativeMemory.AllocZeroed(
                    byteCount: (nuint)sizeof(OverlappedEx));

                Debug.Assert(
                    extendedOverlapped != null,
                    message: "Unexpected null when trying to allocate memory for OverlappedEx structure.");

                extendedOverlapped->ManagedGCHandle = GCHandle.ToIntPtr(managedOverlappedHandle);
                Kernel32Dll.StartThreadpoolIo(_socketThreadPoolIo);

                // Transport providers are required to save WsaBuf structures if the
                // operation is going to be completed in an overlapped manner.
                WsaBuf wsaReceiveBuffer = new()
                {
                    len = (uint)operationUnion.ReceiveOperation.ReceiveBuffer.Length,
                    buf = (byte*)operationUnion.ReceiveOperation.ReceiveBufferPin.Pointer
                };

                uint flags = 0;
                int receiveResult = Ws2Dll.WsaRecv(
                    socketHandle: _socketHandle,
                    lpBuffers: &wsaReceiveBuffer,
                    dwBufferCount: 1,
                    lpNumberOfBytesRecvd: null,
                    lpFlags: &flags,
                    lpOverlapped: (Overlapped*)extendedOverlapped,
                    lpCompletionRoutine: null);

                if (receiveResult == Ws2Dll.SocketError && Ws2Dll.WsaGetLastError() != Kernel32Dll.ErrorIoPending)
                {
                    SendReceiveOperationUnion? pendingOperation =
                        _pendingOperation.PendingOperation.TryClaimOperation();

                    Kernel32Dll.CancelThreadpoolIo(_socketThreadPoolIo);
                    _mutualExclusionSentry.Leave(() =>
                    {
                        pendingOperation?.ReceiveOperation?.ReceiveBufferPin.Dispose();
                        pendingOperation?.ReceiveOperation?.CancellationTokenRegistration?.Dispose();

                        if (pendingOperation?.ReceiveOperation is null)
                        {
                            Debug.WriteLine(
                                "[WARNING] Unexpected null value when trying to claim pending receive operation " +
                                "after failed WSARecv call.");
                        }

                        NativeMemory.Free(extendedOverlapped);
                        managedOverlappedHandle.Free();
                    });

                    throw Ws2Dll.WsaGetLastError() switch
                    {
                        Ws2Dll.WsaEConnAborted => new ConnectionResetException(
                            "Connection reset by the local host."),
                        Ws2Dll.WsaEConnReset =>
                            new ConnectionResetException("Connection reset by the remote host."),
                        _ => new InternalApiException("WSARecv", Ws2Dll.WsaGetLastError())
                    };
                }

                if (receiveResult == 0)
                {
                    Debug.WriteLine("[NOTE] WSARecv has completed synchronously. If you never see Task " +
                                    "completion, then IOCP callback was never called.");
                }

                // See WinApiRemoteConnectionsListener.AcceptAsync for explanation.
                if (cancellationToken.IsCancellationRequested)
                {
                    Debug.WriteLine("[NOTE] WSARecv operation got cancelled" +
                                    " during its set up process.");

                    // This one is slightly more tricky, as we are also using a semaphore
                    // here to protect continuations from running while we are cancelling.
                    // But this function does not use it, so there is no risk of deadlock.
#if DEBUG
                    SendReceiveCancelledCallback(_pendingOperation, disposeCancellation: false);
#else
                    SendReceiveCancelledCallback(_pendingOperation);
#endif
                }

                return operationUnion.ReceiveOperation.CompletionSource.Task;
            }));

        public void Dispose()
        {
#if DEBUG
            SendReceiveCancelledCallback(_pendingOperation, disposeCancellation: true);
#else
            SendReceiveCancelledCallback(_pendingOperation);
#endif

            _disposeSentry.MarkDisposed(() =>
            {
                // Detaches the socket from its outer scope.
                // While its factory will still ensure proper disposal even without this, it is cleaner to do so.
                _socketScope.Dispose();

                // Dispose resources managed by the system.
                _socketHandle.Dispose();
                _socketThreadPoolIo.Dispose();
                _disposeSentry.Dispose();
            });
        }
    }
}
