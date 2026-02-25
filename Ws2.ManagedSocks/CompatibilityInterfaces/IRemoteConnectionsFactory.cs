using System;
using System.Threading;
using System.Threading.Tasks;
using Ws2.ManagedSocks.Exceptions;

namespace Ws2.ManagedSocks.CompatibilityInterfaces
{
    /// <summary>
    /// Main point of interaction for creating external connections. Ensures that underlying API
    /// is properly configured for as long as this object is alive. Defines the "root scope" for all connections created,
    /// as soon as the instance is disposed, all created connections and listeners become invalid (that is, are also disposed).
    /// There maybe multiple instances, disposing one instance does not affect others. In order to guarantee simpler internal
    /// implementation, only one pending asynchronous operation is allowed per instance. This applies to this factory,
    /// listener, and connection objects.
    /// </summary>
    /// <remarks>
    /// Internally, the implementation of this interface initializes Windows Sockets 2 API (Ws2_32.dll) on creation by
    /// calling WSAStartup, and cleans up the API on disposal by calling WSACleanup. Also, the instance of this interface
    /// tracks all created connections, and disposes them when this instance is disposes by calling Dispose(). As this object
    /// must internally maintain information about all created connections, it can become a bottleneck in a multithreaded
    /// environment, so consider using multiple instances if you plan to create a large number of connections.
    /// </remarks>
    public interface IRemoteConnectionsFactory : IDisposable
    {
        /// <summary>
        /// Asynchronously establishes a remote connection to the specified host and port. Cancellation is not
        /// guaranteed to be immediate. It is not guaranteed that RST packets will be sent to the remote endpoint on cancellation.
        /// Use other synchronization mechanisms to ensure that the Task is completed before proceeding. Only one pending connection
        /// operation per instance is supported; calling this method again will result in an <see cref="OperationAlreadyPendingException"/>.
        /// </summary>
        /// <remarks>
        /// If the connection cannot be established, the returned task will be faulted with an
        /// appropriate exception. This method does not guarantee that the remote endpoint is reachable; callers should
        /// handle connection failures as needed.
        /// </remarks>
        /// <param name="localHost">The local DNS name or IP address to bind the connection to. Cannot be null or empty.</param>
        /// <param name="localPort">The local network port number to bind the connection to. Must be between 1 and 65535.</param>
        /// <param name="remoteHost">The DNS name or IP address of the remote host to connect to. Cannot be null or empty.</param>
        /// <param name="remotePort">The network port number on the remote host. Must be between 1 and 65535.</param>
        /// <param name="cancellationToken">A token that can be used to cancel the connection attempt before it completes.</param>
        /// <returns>A task that represents the asynchronous operation. The task result contains <see
        /// cref="IRemoteConnection"/> representing the established connection.</returns>
        /// <exception cref="OperationCanceledException"/>
        /// <exception cref="ObjectDisposedException"/>
        /// <exception cref="InternalApiException"/>
        /// <exception cref="OperationAlreadyPendingException"/>
        Task<IRemoteConnection> ConnectAsync(
            string localHost,
            int localPort,
            string remoteHost,
            int remotePort,
            CancellationToken cancellationToken = default
        );

        /// <summary>
        /// Starts listening for incoming remote connections on the specified host and port. Look into <see cref="IRemoteConnectionsListener"/>.
        /// </summary>
        /// <remarks>The returned listener must be disposed to release network resources. This
        /// method does not block; the listener operates asynchronously.</remarks>
        /// <param name="host">The host name or IP address on which to listen for incoming connections. Cannot be null or empty.</param>
        /// <param name="port">The port number on which to listen for incoming connections. Must be in the range 1 to 65535.</param>
        /// <param name="maximumPendingConnections">The maximum number of pending connections that can be queued. Must be a positive integer.</param>
        /// <returns>
        /// An object that manages the remote connections listener. The listener will accept incoming connections until
        /// it is disposed.
        /// </returns>
        /// <exception cref="ObjectDisposedException"/>
        /// <exception cref="InternalApiException"/>
        /// <exception cref="ArgumentOutOfRangeException"/>
        IRemoteConnectionsListener StartListening(string host, int port, int maximumPendingConnections);
    }
}