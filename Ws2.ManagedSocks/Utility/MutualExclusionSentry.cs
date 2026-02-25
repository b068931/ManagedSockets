using System.Threading;

namespace Ws2.ManagedSocks.Utility;

/// <summary>
/// Provides a lightweight, thread-safe mutual exclusion mechanism that enforces exclusive access using a generic
/// exception type for error handling.
/// </summary>
/// <remarks>This type enables non-blocking mutual exclusion for critical sections, allowing callers to
/// attempt entry and handle failure by throwing a specified exception type. It is intended for scenarios where
/// exclusive access must be enforced without traditional locking constructs. The type is not reentrant; attempting
/// to enter the section multiple times from the same thread without leaving will result in an exception.</remarks>
/// <typeparam name="T">The type of exception to throw when exclusive access cannot be acquired. Must derive from Exception and have a
/// parameterless constructor.</typeparam>
internal class MutualExclusionSentry<T> where T : Exception
{
    private const ulong FlagSet = 1;
    private const ulong FlagCleared = 0;

    private ulong _accessFlag = 0;

    /// <summary>
    /// Attempts to acquire exclusive access in a thread-safe manner without blocking.
    /// </summary>
    /// <returns>true if exclusive access was successfully acquired; otherwise, false.</returns>
    private bool TryEnter()
    {
        return Interlocked.Exchange(ref _accessFlag, FlagSet) == FlagCleared;
    }

    /// <summary>
    /// Attempts to enter the resource, throwing an exception of type T if the operation fails.
    /// </summary>
    /// <param name="exception">The exception to throw if the resource cannot be entered.</param>
    private void Enter(T exception)
    {
        if (!TryEnter())
        {
            throw exception;
        }
    }

    /// <summary>
    /// Releases the mutual exclusion section previously entered by the current thread.
    /// </summary>
    /// <remarks>This method should be called only after a successful call to the enter
    /// method. Calling this method without first entering the mutual exclusion section will result in an
    /// exception.</remarks>
    /// <exception cref="InvalidOperationException"/>
    private void Leave()
    {
        if (Interlocked.Exchange(ref _accessFlag, FlagCleared) != FlagSet)
        {
            throw new InvalidOperationException("Attempted to leave a mutual exclusion section that was not entered.");
        }
    }

    /// <summary>
    /// Enters the mutual exclusion section and executes the provided action while exclusive access is held.
    /// </summary>
    /// <param name="workAction">The action to execute after successfully acquiring exclusive access.</param>
    /// <param name="exception">Exception instance to throw if exclusive access cannot be acquired.</param>
    /// <remarks>
    /// This method acquires exclusive access and then invokes <paramref name="workAction"/>. It does NOT automatically release the exclusion; callers must
    /// invoke <see cref="Leave(Action)"/> (or an equivalent release method) to relinquish exclusive access when appropriate.
    /// </remarks>
    public void Enter(T exception, Action workAction)
    {
        ArgumentNullException.ThrowIfNull(workAction);
        ArgumentNullException.ThrowIfNull(exception);

        Enter(exception);
        workAction();
    }

    /// <summary>
    /// Enters the mutual exclusion section, executes the provided function, and returns its value.
    /// </summary>
    /// <typeparam name="TR">The return type produced by <paramref name="workFunc"/>.</typeparam>
    /// <param name="workFunc">The function to execute after successfully acquiring exclusive access.</param>
    /// <param name="exception">Exception instance to throw if exclusive access cannot be acquired.</param>
    /// <remarks>
    /// This method acquires exclusive access and then invokes <paramref name="workFunc"/>. It does NOT automatically release the exclusion; callers must
    /// invoke <see cref="Leave(Action)"/> (or an equivalent release method) to relinquish exclusive access when appropriate.
    /// </remarks>
    public TR Enter<TR>(T exception, Func<TR> workFunc)
    {
        ArgumentNullException.ThrowIfNull(workFunc);
        ArgumentNullException.ThrowIfNull(exception);

        Enter(exception);
        return workFunc();
    }

    /// <summary>
    /// Leaves the mutual exclusion section and executes the provided action.
    /// </summary>
    /// <param name="workAction">The action to execute immediately before releasing exclusive access.</param>
    /// <remarks>
    /// Use this method to perform any finalization or cleanup outside the protected section after relinquishing exclusive access.
    /// It must only be called after a successful call to one of the <c>Enter</c> overloads.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Thrown if the mutual exclusion section was not previously entered.</exception>
    public void Leave(Action workAction)
    {
        ArgumentNullException.ThrowIfNull(workAction);

        Leave();
        workAction();
    }
}