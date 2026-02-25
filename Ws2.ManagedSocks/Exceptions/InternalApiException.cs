using System;

namespace Ws2.ManagedSocks.Exceptions;

/// <summary>
/// Represents an exception that is thrown when an internal Windows Sockets 2 (Winsock) API function fails and
/// returns an error code.
/// </summary>
/// <remarks>
/// This exception provides information about the specific API function and error code associated
/// with the failure. The <see cref="Exception.HelpLink"/> property is set to the official Microsoft documentation
/// for Winsock error codes.
/// </remarks>
public class InternalApiException : ManagedSocksException
{
    private const string WinsockErrorCodesMsdn = 
        "https://learn.microsoft.com/en-us/windows/win32/winsock/windows-sockets-error-codes-2";

    private static string ConstructErrorMessage(string? apiFunctionName, int? errorCode)
    {
        return $"{apiFunctionName ?? "Unspecified"} internal Windows Sockets 2 API function has " +
               $"failed with {errorCode?.ToString() ?? "an unspecified"} error code.";
    }

    /// <summary>
    /// Initializes a new instance of the InternalApiException class with an optional API function name and error
    /// code, providing additional context for the exception.
    /// </summary>
    /// <remarks>
    /// The exception message is constructed using the provided API function name and error
    /// code to aid in diagnosing internal API errors. The HelpLink property is set to reference Winsock error codes
    /// documentation for further information. Other constructors do not set the HelpLink property.
    /// </remarks>
    /// <param name="apiFunctionName">The name of the API function where the error occurred, or null if not specified.</param>
    /// <param name="errorCode">The error code associated with the API failure, or null if not specified.</param>
    public InternalApiException(string? apiFunctionName = null, int? errorCode = null)
        : base(ConstructErrorMessage(apiFunctionName, errorCode))
    {
        base.HelpLink = WinsockErrorCodesMsdn;
    }

    public InternalApiException(string message)
        : base(message)
    {
    }

    public InternalApiException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}