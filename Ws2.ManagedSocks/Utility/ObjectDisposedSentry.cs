using System.Diagnostics;
using System.Threading;

namespace Ws2.ManagedSocks.Utility;

/// <summary>
/// Provides a thread-safe mechanism to track and enforce the disposed state of an object, ensuring that operations
/// cannot be performed after disposal.
/// </summary>
/// <remarks>This type is intended to be used as a helper within other classes to manage and guard against usage
/// after disposal. It ensures that concurrent operations are protected and that attempts to use the object after
/// disposal result in an ObjectDisposedException. Thread safety is maintained through internal locking.</remarks>
/// <param name="objectName">The name of the object being tracked for disposal. Used in exception messages to identify the disposed object.
/// Cannot be null.</param>
internal sealed class ObjectDisposedSentry(string objectName) : IDisposable
{
    private const ulong FlagSet = 1;
    private const ulong FlagClear = 0;
    private const int BackoffSpinCount = 10;

    /// <summary>
    /// Specifies whether the object has been disposed.
    /// </summary>
    private ulong _objectDisposedFlag;

    /// <summary>
    /// A semaphore to ensure that object can't be disposed while another operation is in progress.
    /// Support recursion to allow methods inside RunAction/RunFunc to call other methods guarded by this sentry.
    /// RunAction/RunFunc can be called multiple times concurrently.
    /// </summary>
    private readonly ReaderWriterLockSlim _disposeLock = 
        new(LockRecursionPolicy.SupportsRecursion);

    /// <summary>
    /// Synchronizes access to "_disposeLock" to ensure that it won't ever be used after being disposed.
    /// Using spin lock here to minimize overhead since this lock is only held very briefly.
    /// </summary>
    private SpinLock _disposeCoherencyLock;

    /// <summary>
    /// Specifies the name of the object for debugging purposes.
    /// </summary>
    private readonly string _objectName = objectName;

    /// <summary>
    /// Marks the object as disposed. After calling this method, any further operations will throw an ObjectDisposedException.
    /// Calling this method multiple times is safe and has no additional effect. The provided cleanup action is executed only once.
    /// </summary>
    /// <param name="cleanUpAction">An action to perform cleanup when the object is marked as disposed. Cannot be null.</param>
    public void MarkDisposed(Action cleanUpAction)
    {
        ArgumentNullException.ThrowIfNull(cleanUpAction);

        // Ensure that no other actions can be started while we are setting the disposed state.
        bool locked = false;
        do
        {
            _disposeCoherencyLock.TryEnter(ref locked);
            if (!locked)
            {
                Thread.SpinWait(iterations: BackoffSpinCount);
            }
        } while (!locked);

        // Early exit if already disposed. Otherwise, notify potentially spinning threads that the object is now disposed.
        if (Interlocked.Exchange(ref _objectDisposedFlag, FlagSet) != FlagClear)
        {
            _disposeCoherencyLock.Exit(useMemoryBarrier: false);
            return;
        }

        // Ensure that no other actions are in progress.
        _disposeLock.EnterWriteLock();
        _disposeCoherencyLock.Exit(useMemoryBarrier: false);


        // Call the cleanup action outside the lock to allow it to dispose this object.
        // That is, call Dispose() for this object inside the cleanup action.
        _disposeLock.ExitWriteLock();
        cleanUpAction();
    }

    /// <summary>
    /// Executes the specified action while ensuring the object cannot be disposed. Allows multiple concurrent executions.
    /// </summary>
    /// <param name="action">The action to execute. Cannot be null.</param>
    /// <exception cref="ObjectDisposedException">Thrown if the object has been disposed.</exception>
    public void RunAction(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        bool locked = false;
        do
        {
            _disposeCoherencyLock.TryEnter(ref locked);
            if (!locked && Interlocked.Read(ref _objectDisposedFlag) == FlagSet)
            {
                // Object is disposed, no need to wait for the lock.
                throw new ObjectDisposedException(_objectName);
            }

            if (!locked)
            {
                Thread.SpinWait(iterations: BackoffSpinCount);
            }
        } while (!locked);

        try
        {
            // Don't touch _disposeLock if we are already disposed.
            // MarkDisposed either acquired the lock and set the flag, or it will wait for us to finish.
            if (Interlocked.Read(ref _objectDisposedFlag) == FlagSet)
            {
                throw new ObjectDisposedException(_objectName);
            }

            // Free dispose coherency lock only after we acquired the dispose lock.
            // This ensures that _disposeLock won't be disposed while we are using it.
            // MarkDisposed acquires _disposeCoherencyLock first, so this ordering prevents deadlocks.
            // MarkDisposed will be forced to wait until we finish our action.
            _disposeLock.EnterReadLock();
        }
        finally
        {
            _disposeCoherencyLock.Exit(useMemoryBarrier: false);
        }

        try
        {
            // Now we will either see that the object has been disposed, or we can safely run the action.
            if (Interlocked.Read(ref _objectDisposedFlag) == FlagSet)
            {
                throw new ObjectDisposedException(_objectName);
            }

            action();
        }
        finally
        {
            _disposeLock.ExitReadLock();
        }
    }

    /// <summary>
    /// Executes the specified function delegate ensuring the object has not been disposed.
    /// Returns the value produced by the function.
    /// </summary>
    /// <remarks>This method acquires a read lock for the duration of the function execution to ensure
    /// thread safety. The function delegate should not attempt to access members that may cause a deadlock or
    /// re-enter this method.</remarks>
    /// <typeparam name="T">The type of the value returned by the function delegate.</typeparam>
    /// <param name="func">The function delegate to execute. Cannot be null.</param>
    /// <returns>The value returned by the executed function delegate.</returns>
    /// <exception cref="ObjectDisposedException"/>
    public T RunFunc<T>(Func<T> func)
    {
        // See RunAction for comments.
        ArgumentNullException.ThrowIfNull(func);

        bool locked = false;
        do
        {
            _disposeCoherencyLock.TryEnter(ref locked);
            if (!locked && Interlocked.Read(ref _objectDisposedFlag) == FlagSet)
            {
                throw new ObjectDisposedException(_objectName);
            }

            if (!locked)
            {
                Thread.SpinWait(iterations: BackoffSpinCount);
            }
        } while (!locked);

        try
        {
            if (Interlocked.Read(ref _objectDisposedFlag) == FlagSet)
            {
                throw new ObjectDisposedException(_objectName);
            }

            _disposeLock.EnterReadLock();
        }
        finally
        {
            _disposeCoherencyLock.Exit(useMemoryBarrier: false);
        }

        try
        {
            if (Interlocked.Read(ref _objectDisposedFlag) == FlagSet)
            {
                throw new ObjectDisposedException(_objectName);
            }

            return func();
        }
        finally
        {
            _disposeLock.ExitReadLock();
        }
    }

    /// <summary>
    /// Releases all resources used by the current instance. Call it inside MarkDisposed.
    /// Otherwise, does nothing.
    /// </summary>
    public void Dispose()
    {
        // Leak resources if this function is called without MarkDisposed.
        if (Interlocked.Read(ref _objectDisposedFlag) == FlagSet)
        {
            _disposeLock.Dispose();
        }
        else
        {
            Debug.WriteLine("[ERROR] ObjectDisposedSentry can't be disposed without calling MarkDisposed.");
        }
    }
}