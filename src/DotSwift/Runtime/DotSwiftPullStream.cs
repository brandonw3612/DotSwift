using System.Runtime.InteropServices;
using DotSwift.Wire;

namespace DotSwift.Runtime;

/// <summary>
/// Non-generic dispatch contract implemented by <see cref="DotSwiftAsyncEnumerableBox{T}"/>
/// so a single module-level C ABI entry point can instantiate typed pull enumerators.
/// </summary>
internal interface IDotSwiftAsyncEnumerableBox
{
    nint CreateEnumerator();
}

/// <summary>
/// Non-generic dispatch contract implemented by <see cref="DotSwiftPullEnumeratorState{T}"/>
/// so module-level C ABI entry points can drive <c>MoveNextAsync</c>, cancellation, and disposal.
/// </summary>
internal interface IDotSwiftPullEnumerator
{
    void MoveNext(nint requestContext, nint callbackPtr);
    void Cancel();
    void DisposeFromSwift();
}

/// <summary>
/// NativeAOT-safe runtime helpers for pull-based <see cref="IAsyncEnumerable{T}"/> streams bridged to Swift
/// <c>DotSwiftAsyncStream&lt;Element&gt;</c> with lossless demand-driven backpressure.
/// </summary>
public static unsafe class DotSwiftPullStream
{
    /// <summary>
    /// Allocates a <see cref="GCHandle"/> wrapping a lazy <see cref="IAsyncEnumerable{T}"/> factory
    /// and its wire item serializer for repeated Swift iteration.
    /// </summary>
    /// <typeparam name="T">The yielded item type of the async sequence.</typeparam>
    /// <param name="factory">Factory invoked per iterator with that iterator's <see cref="CancellationToken"/>.</param>
    /// <param name="serializeItem">Serializer encoding each yielded item into an owned <see cref="DotSwiftBuffer"/>.</param>
    /// <returns>An opaque handle to the allocated stream sequence box.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="factory"/> or <paramref name="serializeItem"/> is <see langword="null"/>.
    /// </exception>
    public static nint Create<T>(
        Func<CancellationToken, IAsyncEnumerable<T>> factory,
        Func<T, DotSwiftBuffer> serializeItem)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(serializeItem);
        var box = new DotSwiftAsyncEnumerableBox<T>(factory, serializeItem);
        return GCHandle.ToIntPtr(GCHandle.Alloc(box));
    }

    /// <summary>
    /// Releases the <see cref="GCHandle"/> of a stream sequence created by <see cref="Create{T}"/>.
    /// Called by Swift sequence storage <c>deinit</c>. Does nothing if <paramref name="streamHandle"/> is zero.
    /// </summary>
    /// <param name="streamHandle">An opaque stream handle previously returned by <see cref="Create{T}"/>.</param>
    public static void Release(nint streamHandle)
    {
        if (streamHandle == 0) return;
        GCHandle.FromIntPtr(streamHandle).Free();
    }

    /// <summary>
    /// Creates a new pull-based enumerator state machine for <paramref name="streamHandle"/>.
    /// Does not invoke <see cref="IAsyncEnumerable{T}.GetAsyncEnumerator"/> until the first <see cref="MoveNext"/>.
    /// </summary>
    /// <param name="streamHandle">An opaque stream handle previously returned by <see cref="Create{T}"/>.</param>
    /// <returns>An opaque enumerator handle, or <c>0</c> if <paramref name="streamHandle"/> is invalid.</returns>
    public static nint CreateEnumerator(nint streamHandle)
    {
        if (streamHandle == 0) return 0;

        var gcHandle = GCHandle.FromIntPtr(streamHandle);
        return gcHandle.Target is IDotSwiftAsyncEnumerableBox box
            ? box.CreateEnumerator()
            : 0;
    }

    /// <summary>
    /// Requests the next item from <paramref name="enumeratorHandle"/>, guaranteeing that
    /// <paramref name="callbackPtr"/> is invoked exactly once with <paramref name="requestContext"/>
    /// (status <c>0</c> = item, <c>1</c> = completed, <c>2</c> = error, <c>3</c> = cancelled).
    /// </summary>
    /// <param name="enumeratorHandle">An opaque enumerator handle returned by <see cref="CreateEnumerator"/>.</param>
    /// <param name="requestContext">Opaque per-request Swift context pointer forwarded back to <paramref name="callbackPtr"/>.</param>
    /// <param name="callbackPtr">Pointer to the Swift <c>@convention(c)</c> completion callback.</param>
    public static void MoveNext(nint enumeratorHandle, nint requestContext, nint callbackPtr)
    {
        if (enumeratorHandle == 0)
        {
            InvokeCallback(callbackPtr, requestContext, status: 1, default);
            return;
        }

        var gcHandle = GCHandle.FromIntPtr(enumeratorHandle);
        if (gcHandle.Target is IDotSwiftPullEnumerator enumerator)
        {
            enumerator.MoveNext(requestContext, callbackPtr);
        }
        else
        {
            InvokeCallback(callbackPtr, requestContext, status: 1, default);
        }
    }

    /// <summary>
    /// Cancels the enumerator's <see cref="CancellationTokenSource"/> without disposing its handle.
    /// Does nothing if <paramref name="enumeratorHandle"/> is zero.
    /// </summary>
    /// <param name="enumeratorHandle">An opaque enumerator handle returned by <see cref="CreateEnumerator"/>.</param>
    public static void CancelEnumerator(nint enumeratorHandle)
    {
        if (enumeratorHandle == 0) return;

        var gcHandle = GCHandle.FromIntPtr(enumeratorHandle);
        if (gcHandle.Target is IDotSwiftPullEnumerator enumerator)
        {
            enumerator.Cancel();
        }
    }

    /// <summary>
    /// Signals from Swift iterator <c>deinit</c> that Swift will make no further calls on
    /// <paramref name="enumeratorHandle"/>. Non-blocking: .NET cancels any in-flight <c>MoveNextAsync</c>,
    /// awaits its completion before running <see cref="IAsyncDisposable.DisposeAsync"/>, and frees the
    /// enumerator's <see cref="GCHandle"/> itself once disposal finishes.
    /// Does nothing if <paramref name="enumeratorHandle"/> is zero.
    /// </summary>
    /// <param name="enumeratorHandle">An opaque enumerator handle returned by <see cref="CreateEnumerator"/>.</param>
    public static void DisposeEnumerator(nint enumeratorHandle)
    {
        if (enumeratorHandle == 0) return;

        var gcHandle = GCHandle.FromIntPtr(enumeratorHandle);
        if (gcHandle.Target is IDotSwiftPullEnumerator enumerator)
        {
            enumerator.DisposeFromSwift();
        }
    }

    internal static void InvokeCallback(nint callbackPtr, nint context, byte status, DotSwiftBuffer payload)
    {
        if (callbackPtr == 0)
        {
            DotSwiftBuffer.Free(payload);
            return;
        }

        ((delegate* unmanaged[Cdecl]<nint, byte, DotSwiftBuffer, void>)callbackPtr)(context, status, payload);
    }

    internal static DotSwiftBuffer EncodeException(Exception ex)
    {
        var writer = new DotSwiftWireWriter();
        try
        {
            writer.WriteString(ex.GetType().FullName ?? "System.Exception");
            writer.WriteString(ex.Message ?? string.Empty);
            writer.WriteString(ex.StackTrace ?? string.Empty);
            return writer.DetachBuffer();
        }
        catch
        {
            writer.Dispose();
            return default;
        }
    }
}

internal sealed class DotSwiftAsyncEnumerableBox<T> : IDotSwiftAsyncEnumerableBox
{
    private readonly Func<CancellationToken, IAsyncEnumerable<T>> _factory;
    private readonly Func<T, DotSwiftBuffer> _serializeItem;

    public DotSwiftAsyncEnumerableBox(
        Func<CancellationToken, IAsyncEnumerable<T>> factory,
        Func<T, DotSwiftBuffer> serializeItem)
    {
        _factory = factory;
        _serializeItem = serializeItem;
    }

    public nint CreateEnumerator() => DotSwiftPullEnumeratorState<T>.Allocate(_factory, _serializeItem);
}

/// <summary>
/// Thread-safe, self-owning pull enumerator state machine for a single Swift <c>AsyncIterator</c> instance.
/// Enforces single-in-flight <c>MoveNextAsync</c>, serializes <c>DisposeAsync</c> strictly after any active
/// <c>MoveNextAsync</c>, and frees its own <see cref="GCHandle"/> only after both Swift abandonment and
/// <see cref="IAsyncDisposable.DisposeAsync"/> have completed.
/// </summary>
internal sealed class DotSwiftPullEnumeratorState<T> : IDotSwiftPullEnumerator
{
    private readonly object _gate = new();
    private readonly Func<CancellationToken, IAsyncEnumerable<T>> _factory;
    private readonly Func<T, DotSwiftBuffer> _serializeItem;
    private readonly CancellationTokenSource _cts = new();

    private GCHandle _selfHandle;
    private IAsyncEnumerator<T>? _enumerator;
    private bool _inFlight;
    private bool _completed;
    private bool _swiftDisposed;
    private bool _disposeStarted;
    private bool _disposeCompleted;
    private bool _ctsDisposed;

    private DotSwiftPullEnumeratorState(
        Func<CancellationToken, IAsyncEnumerable<T>> factory,
        Func<T, DotSwiftBuffer> serializeItem)
    {
        _factory = factory;
        _serializeItem = serializeItem;
    }

    public static nint Allocate(
        Func<CancellationToken, IAsyncEnumerable<T>> factory,
        Func<T, DotSwiftBuffer> serializeItem)
    {
        var state = new DotSwiftPullEnumeratorState<T>(factory, serializeItem);
        var handle = GCHandle.Alloc(state);
        state._selfHandle = handle;
        return GCHandle.ToIntPtr(handle);
    }

    public void MoveNext(nint requestContext, nint callbackPtr)
    {
        bool startMoveNext = false;
        bool concurrentError = false;
        bool alreadyCompleted = false;
        bool alreadyCancelled = false;

        lock (_gate)
        {
            if (_inFlight)
            {
                concurrentError = true;
            }
            else if (_swiftDisposed || _cts.IsCancellationRequested)
            {
                alreadyCancelled = true;
            }
            else if (_completed)
            {
                alreadyCompleted = true;
            }
            else
            {
                _inFlight = true;
                startMoveNext = true;
            }
        }

        if (concurrentError)
        {
            var ex = new InvalidOperationException(
                "Concurrent MoveNextAsync calls on the same DotSwiftAsyncStream iterator are not supported.");
            DotSwiftPullStream.InvokeCallback(callbackPtr, requestContext, status: 2, DotSwiftPullStream.EncodeException(ex));
            return;
        }

        if (alreadyCancelled)
        {
            DotSwiftPullStream.InvokeCallback(callbackPtr, requestContext, status: 3, default);
            return;
        }

        if (alreadyCompleted)
        {
            DotSwiftPullStream.InvokeCallback(callbackPtr, requestContext, status: 1, default);
            return;
        }

        if (startMoveNext)
        {
            _ = RunMoveNextAsync(requestContext, callbackPtr);
        }
    }

    public void Cancel()
    {
        CancellationTokenSource? ctsToCancel = null;
        lock (_gate)
        {
            if (!_ctsDisposed)
            {
                ctsToCancel = _cts;
            }
        }

        if (ctsToCancel is not null)
        {
            try
            {
                ctsToCancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Ignore if already disposed concurrently.
            }
        }
    }

    public void DisposeFromSwift()
    {
        bool shouldStartDispose = false;
        bool canFreeSelfNow = false;
        CancellationTokenSource? ctsToCancel = null;

        lock (_gate)
        {
            if (_swiftDisposed) return;
            _swiftDisposed = true;
            _completed = true;

            if (!_ctsDisposed)
            {
                ctsToCancel = _cts;
            }

            if (!_inFlight)
            {
                if (!_disposeStarted)
                {
                    _disposeStarted = true;
                    shouldStartDispose = true;
                }
                else if (_disposeCompleted)
                {
                    canFreeSelfNow = true;
                }
            }
        }

        if (ctsToCancel is not null)
        {
            try
            {
                ctsToCancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Ignore if already disposed concurrently.
            }
        }

        if (shouldStartDispose)
        {
            _ = RunDisposeAsync();
        }
        else if (canFreeSelfNow)
        {
            FreeSelfHandle();
        }
    }

    private async Task RunMoveNextAsync(nint requestContext, nint callbackPtr)
    {
        byte status;
        DotSwiftBuffer payload = default;
        bool shouldStartDispose = false;

        try
        {
            if (_enumerator is null)
            {
                var enumerable = _factory(_cts.Token);
                if (enumerable is null)
                {
                    throw new NullReferenceException("Exported IAsyncEnumerable method returned null.");
                }

                _enumerator = enumerable.GetAsyncEnumerator(_cts.Token);
            }

            bool hasNext = await _enumerator.MoveNextAsync().ConfigureAwait(false);
            if (hasNext)
            {
                bool abandoned;
                lock (_gate)
                {
                    abandoned = _swiftDisposed;
                }

                if (abandoned)
                {
                    status = 3;
                }
                else
                {
                    var item = _enumerator.Current;
                    payload = _serializeItem(item);
                    status = 0;
                }
            }
            else
            {
                status = 1;
            }
        }
        catch (OperationCanceledException)
        {
            status = 3;
        }
        catch (Exception ex)
        {
            status = 2;
            payload = DotSwiftPullStream.EncodeException(ex);
        }

        lock (_gate)
        {
            _inFlight = false;
            if (status != 0)
            {
                _completed = true;
            }

            if ((_completed || _swiftDisposed) && !_disposeStarted)
            {
                _disposeStarted = true;
                shouldStartDispose = true;
            }
        }

        if (shouldStartDispose)
        {
            _ = RunDisposeAsync();
        }

        DotSwiftPullStream.InvokeCallback(callbackPtr, requestContext, status, payload);
    }

    private async Task RunDisposeAsync()
    {
        try
        {
            if (_enumerator is not null)
            {
                await _enumerator.DisposeAsync().ConfigureAwait(false);
                _enumerator = null;
            }
        }
        catch
        {
            // Disposal runs asynchronously after stream completion or Swift deinit;
            // swallow exceptions to avoid unobserved Task faults.
        }

        bool canFreeSelfNow;
        CancellationTokenSource ctsToDispose;
        lock (_gate)
        {
            _disposeCompleted = true;
            _ctsDisposed = true;
            ctsToDispose = _cts;
            canFreeSelfNow = _swiftDisposed;
        }

        ctsToDispose.Dispose();

        if (canFreeSelfNow)
        {
            FreeSelfHandle();
        }
    }

    private void FreeSelfHandle()
    {
        GCHandle handleToFree;
        lock (_gate)
        {
            if (!_selfHandle.IsAllocated) return;
            handleToFree = _selfHandle;
            _selfHandle = default;
        }

        handleToFree.Free();
    }
}
