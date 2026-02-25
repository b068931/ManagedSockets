using System;
using System.Threading;
using System.Threading.Tasks;
using Ws2.ManagedSocks.Exceptions;

namespace Ws2.ManagedSocks.CompatibilityInterfaces
{
    /// <summary>
    /// Defines a contract for listening to remote connection events. Disposes all connections created with a specific instance.
    /// Will also be disposed by its parent <see cref="IRemoteConnectionsFactory"/>, along with all created connections.
    /// </summary>
    /// <remarks>
    /// This interface has only function defined for accepting connections. Calling that function
    /// before you have any pending connections causes returned Task to complete asynchronously. Otherwise,
    /// it may complete immediately.
    /// </remarks>
    public interface IRemoteConnectionsListener : IDisposable
    {
        /// <summary>
        /// Asynchronously waits for and accepts an incoming remote connection request. Only one pending
        /// accept operation per instance is supported; calling this method again will result in an <see cref="OperationAlreadyPendingException"/>
        /// </summary>
        /// <param name="cancellationToken">A cancellation token that can be used to cancel the wait operation before a connection is accepted.</param>
        /// <returns>A task that represents the asynchronous operation. The task result contains <see
        /// cref="IRemoteConnection"/> representing the accepted remote connection.</returns>
        /// <exception cref="ObjectDisposedException"/>
        /// <exception cref="InternalApiException"/>
        /// <exception cref="OperationCanceledException"/>
        Task<IRemoteConnection> AcceptConnectionAsync(CancellationToken cancellationToken = default);
    }
}
