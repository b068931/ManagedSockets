using System.Collections.Concurrent;
using System.Diagnostics;

namespace Ws2.ManagedSocks.Utility;

/// <summary>
/// Represents a scope for managing the lifetime of disposable objects within a dependency graph. Provides functionality
/// to register, track, and dispose of scoped objects in a hierarchical manner.
/// </summary>
/// <remarks>A ScopeDependency instance is used to control the disposal of objects that are registered within its
/// scope. When the scope is disposed, all registered objects are also disposed. Scopes can be nested, allowing for
/// hierarchical lifetime management where child scopes are disposed when their parent is disposed.</remarks>
internal class ScopeDependency : IDisposable
{
    /// <summary>
    /// Represents information about a parent scope and its associated index within a dependency graph.
    /// </summary>
    private struct ParentScopeInfo
    {
        public ScopeDependency ParentScope;
        public ulong MyIndex;
    }

    /// <summary>
    /// Tracks whether the current instance of the ScopeDependency class has been disposed. Ensures that all actions
    /// are completed before disposal. Won't allow other operations once object has been disposed.
    /// </summary>
    /// <remarks>This field is used to detect and prevent operations on an object that has already
    /// been disposed. It is intended for internal use to support the implementation of the IDisposable
    /// pattern.</remarks>
    private readonly ObjectDisposedSentry _disposeSentry = new (nameof(ScopeDependency));

    /// <summary>
    /// Used to generate unique indexes for scoped objects.
    /// </summary>
    private ulong _objectIndexCounter;

    /// <summary>
    /// Information about the parent scope, if any.
    /// </summary>
    private readonly ParentScopeInfo? _parentScope;

    /// <summary>
    /// Objects registered within this scope.
    /// </summary>
    private readonly ConcurrentDictionary<ulong, IDisposable> _scopedObjects;

    /// <summary>
    /// Queue for reusing disposed object indexes.
    /// </summary>
    private readonly ConcurrentQueue<ulong> _disposedObjectIndexes;

    private ScopeDependency(ParentScopeInfo? parentScope = null)
    {
        _objectIndexCounter = 0;
        _parentScope = parentScope;
        _scopedObjects = new ConcurrentDictionary<ulong, IDisposable>();
        _disposedObjectIndexes = new ConcurrentQueue<ulong>();
    }

    /// <summary>
    /// Removes the current object from its parent scope.
    /// </summary>
    private void RemoveFromParentScope()
    {
        if (_parentScope is null)
        {
            return;
        }

        ParentScopeInfo parentInfo = _parentScope.Value;
        if (!parentInfo.ParentScope._scopedObjects.TryRemove(parentInfo.MyIndex, out IDisposable? _))
        {
            // Will happen when the object is being disposed by the parent scope.
            return;
        }

        // Enqueue the index for reuse in the parent scope.
        // This must be done after removing the object because the index might be reused immediately.
        parentInfo.ParentScope._disposedObjectIndexes.Enqueue(parentInfo.MyIndex);
    }

    /// <summary>
    /// Creates a new root lifetime dependency scope for objects.
    /// </summary>
    /// <returns>A new instance of <see cref="ScopeDependency"/> representing the root scope.</returns>
    public static ScopeDependency CreateRootScope() => 
        new();

    /// <summary>
    /// Registers a new scoped object of type T for the current scope using the specified factory function.
    /// Use parent scope object to remove the object from the parent scope when disposing. Otherwise,
    /// parent object will dispose the child objects automatically.
    /// </summary>
    /// <remarks>The registered object will be tracked and disposed when the scope is disposed. If a
    /// previously disposed object slot is available, it may be reused for the new object.</remarks>
    /// <typeparam name="T">The type of the object to register. Must implement IDisposable.</typeparam>
    /// <param name="objectFactory">A factory function that creates an instance of T. The function receives a ScopeDependency parameter providing
    /// information about the current scope context. Cannot be null.</param>
    /// <returns>The newly created and registered object of type T.</returns>
    /// <exception cref="InvalidOperationException">Thrown if the object factory returns null or if the object cannot be added to the scope.</exception>
    public T RegisterScopedObject<T>(Func<ScopeDependency, T> objectFactory) where T : IDisposable => 
        _disposeSentry.RunFunc(() => 
    {
        ArgumentNullException.ThrowIfNull(objectFactory);

        // First try to reuse an existing index from disposed objects in this scope.
        // If that fails, create a new index.
        if (!_disposedObjectIndexes.TryDequeue(out var index))
        {
            index = Interlocked.Increment(ref _objectIndexCounter);
        }

        T? newObject;
        try
        {
            // Register the new object in the current scope.
            newObject = objectFactory(
                new ScopeDependency(
                    new ParentScopeInfo
                    {
                        ParentScope = this,
                        MyIndex = index
                    }
                )
            );

            if (newObject is null)
            {
                throw new InvalidOperationException("The object factory returned null.");
            }
        }
        catch (Exception)
        {
            // On failure, enqueue the index for reuse.
            _disposedObjectIndexes.Enqueue(index);
            throw;
        }

        // Shouldn't fail since we are using a unique index.
        if (!_scopedObjects.TryAdd(index, newObject))
        {
            newObject.Dispose();

            _disposedObjectIndexes.Enqueue(index);
            throw new InvalidOperationException("Failed to add the object to the scope.");
        }

        return newObject;
    });

    public void Dispose() => 
        _disposeSentry.MarkDisposed(() =>
    {
        // Aggregate exceptions during disposal.
        List<Exception> accumulatedExceptions = new();

        // Dispose all scoped objects in this scope.
        // _disposedSentry ensures no other operations are in progress and prevents new ones from starting.
        foreach (ulong controlledObjectIndex in _scopedObjects.Keys)
        {
            // Handles situation where scoped object might be concurrently removed along with this scope disposal.
            if (_scopedObjects.TryRemove(controlledObjectIndex, out IDisposable? danglingObject))
            {
                try
                {
                    // Intentionally be noisy in debug mode.
                    Debug.WriteLine(
                        $"[WARNING] Object {danglingObject} is being disposed by its parent scope."
                    );

                    danglingObject.Dispose();
                }
                catch (Exception ex)
                {
                    accumulatedExceptions.Add(ex);
                }
            }
        }

        // Sentry calls the callback outside its locks, so it's safe to dispose it here.
        _disposeSentry.Dispose();
        _disposedObjectIndexes.Clear();

        RemoveFromParentScope();
        if (accumulatedExceptions.Count > 0)
        {
            throw new AggregateException("One or more errors occurred during scope disposal.", accumulatedExceptions);
        }
    });
}