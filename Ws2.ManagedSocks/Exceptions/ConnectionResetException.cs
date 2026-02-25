using System;

namespace Ws2.ManagedSocks.Exceptions;

/// <summary>
/// Represents an exception that is thrown when a network connection is reset by a remote host or the local
/// application. This exception is also used to interrupt asynchronous operations on IRemoteConnection.
/// </summary>
/// <remarks>
/// This exception indicates that the connection was either forcibly closed by the remote host or closed
/// by the local application. Either way, IRemoteConnection objects should be considered invalid after this exception.
/// </remarks>
public class ConnectionResetException : ManagedSocksException
{
    public ConnectionResetException()
        : base("The connection was reset either by a remote host or this application.")
    {
    }

    public ConnectionResetException(string message)
        : base(message)
    {
    }

    public ConnectionResetException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}