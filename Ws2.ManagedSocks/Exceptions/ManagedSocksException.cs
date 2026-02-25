using System;

namespace Ws2.ManagedSocks.Exceptions;

/// <summary>
/// Base exception type for all exceptions specific to Windows Sockets 2 exceptions.
/// </summary>
/// <remarks>
/// Check derived exception types for more specific error information. Intended to be used in order to
/// differentiate between exceptions that belong to this library and other exceptions.
/// </remarks>
public class ManagedSocksException : Exception
{
    public ManagedSocksException()
        : base("An error occurred in the Ws2.ManagedSocks library.")
    {
    }

    public ManagedSocksException(string message)
        : base(message)
    {
    }

    public ManagedSocksException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}