using Ws2.ManagedSocks.Exceptions;

namespace Ws2.ManagedSocks.CompatibilityInterfaces
{
    /// <summary>
    /// Object that implements this interface represents a remote connection established to another endpoint.
    /// Allows to send and receive byte streams over the connection. This object will be disposed by its
    /// parent <see cref="IRemoteConnectionsFactory"/> or <see cref="IRemoteConnectionsListener"/> when
    /// the parent is disposed. However, you are expected to dispose all child connections before disposing a parent.
    /// </summary>
    /// <remarks>
    /// Connections must be disposed of after use to free up unmanaged resources. While the finalizer will eventually clean up
    /// allocated resources, relying on it can lead to resource leaks, as there is no way to predict when the garbage collector will run.
    /// Instances of this object will maintain only one pending asynchronous send or receive operation at a time. Trying to start
    /// another operation will result in <see cref="OperationAlreadyPendingException"/>.
    /// </remarks>
    public interface IRemoteConnection : IDisposable
    {
        /// <summary>
        /// Sends a stream of bytes using this connection. Task won't be completed until one of:
        /// all bytes are sent, error is encountered, cancellation token gets set, this object is disposed.
        /// Completed Task does not guarantee that all bytes were consumed by the client, it only guarantees
        /// that all bytes were sent and received properly in the specified order.
        /// </summary>
        /// <param name="bytes">Bytes to send over the connection.</param>
        /// <param name="cancellationToken">Used to cancel execution. It is unspecified how many bytes are sent if the operation gets cancelled.</param>
        /// <returns>Task that you may await to know when the operation is complete.</returns>
        /// <exception cref="OperationAlreadyPendingException"/>
        /// <exception cref="ObjectDisposedException"/>
        /// <exception cref="InternalApiException"/>
        /// <exception cref="ConnectionResetException"/>
        Task SendAsync(Memory<byte> bytes, CancellationToken cancellationToken = default);

        /// <summary>
        /// Receives maximum "count" of bytes. May complete with any amount of bytes received in
        /// range [1, count]. That is, it is guaranteed that at least one byte will be received.
        /// May also complete due to an internal error, object disposal, cancellation token.
        /// </summary>
        /// <param name="count">Specifies the maximum amount of bytes to receive.</param>
        /// <param name="cancellationToken">Used to cancel the operation. All received bytes are discarded. It is unspecified how many bytes are received.</param>
        /// <exception cref="OperationAlreadyPendingException"/>
        /// <exception cref="ObjectDisposedException"/>
        /// <exception cref="InternalApiException"/>
        /// <exception cref="ConnectionResetException"/>
        Task<Memory<byte>> ReceiveAsync(int count, CancellationToken cancellationToken = default);
    }
}
