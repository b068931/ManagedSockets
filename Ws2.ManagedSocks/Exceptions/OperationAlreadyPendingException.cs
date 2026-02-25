using System;

namespace Ws2.ManagedSocks.Exceptions
{
    /// <summary>
    /// An exception that is thrown when an operation is attempted while a previous operation is still
    /// pending. IRemoteConnection, IRemoteConnectionsFactory, IRemoteConnectionsListener objects use this exception.
    /// You must ensure that another operation can be started only when no other operation is in progress on the same instance.
    /// </summary>
    /// <remarks>
    /// IRemoteConnection objects will remain in a valid state even after this exception is thrown. However, you still
    /// should consider treating this exception as a sign of a programming error and fix the code that caused it.
    /// </remarks>
    public class OperationAlreadyPendingException : ManagedSocksException
    {
        public OperationAlreadyPendingException()
            : base("Another operation is already pending on this object.")
        {
        }

        public OperationAlreadyPendingException(string message)
            : base(message)
        {
        }

        public OperationAlreadyPendingException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}