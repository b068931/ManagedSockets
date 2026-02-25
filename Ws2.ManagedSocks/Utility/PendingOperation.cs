namespace Ws2.ManagedSocks.Utility
{
    /// <summary>
    /// Represents a single pending operation of a specified reference type that can be set and later claimed exactly
    /// once.
    /// </summary>
    /// <remarks>This type is intended for scenarios where an operation needs to be published by one component
    /// and claimed by another, ensuring that the operation is only claimed once. Thread safety is provided for setting
    /// and claiming the operation, but only a single operation can be pending at any time.</remarks>
    /// <typeparam name="T">The type of the operation to be managed. Must be a reference type.</typeparam>
    internal class PendingOperation<T> where T : class
    {
        private T? _availableOperation = null;

        /// <summary>
        /// Sets the pending operation to the specified value if no other operation is currently pending.
        /// </summary>
        /// <param name="value">The operation to set as pending. Cannot be null.</param>
        /// <exception cref="InvalidOperationException">Thrown if an operation is already pending.</exception>
        public void SetOperation(T value)
        {
            ArgumentNullException.ThrowIfNull(value);
            if(Interlocked.CompareExchange(ref _availableOperation, value, null) != null)
                throw new InvalidOperationException("An operation is already pending.");
        }

        /// <summary>
        /// Attempts to claim the available operation, if one exists.
        /// </summary>
        /// <remarks>This method is thread-safe. Once an operation is claimed, subsequent calls will
        /// return null until a new operation becomes available.</remarks>
        /// <returns>The claimed operation if available; otherwise, null.</returns>
        public T? TryClaimOperation()
        {
            return Interlocked.Exchange(ref _availableOperation, null);
        }
    }
}
