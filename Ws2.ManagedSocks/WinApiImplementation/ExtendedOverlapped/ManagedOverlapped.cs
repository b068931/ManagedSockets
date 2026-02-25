namespace Ws2.ManagedSocks.WinApiImplementation.ExtendedOverlapped
{
    /// <summary>
    /// Structure which contains managed data associated with an overlapped operation required in order to
    /// run IoCompletionCallback trampoline. This trampoline ensures that no managed exceptions escape into native code.
    /// If they do, aborts the process with exit code 42.
    /// </summary>
    internal class ManagedOverlapped
    {
        /// <summary>
        /// Callback which gets invoked by the trampoline when the overlapped operation completes.
        /// </summary>
        public ManagedIoCompletionCallback ManagedCompletionCallback { get; init; } = null!;

        /// <summary>
        /// Client-defined context object associated with the overlapped operation.
        /// Passed directly to the <see cref="ManagedCompletionCallback"/> as is.
        /// </summary>
        public object? Context { get; init; }
    }
}
