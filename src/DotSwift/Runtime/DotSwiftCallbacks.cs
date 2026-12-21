using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using DotSwift.Wire;

namespace DotSwift.Runtime;

/// <summary>
/// Blittable C ABI descriptor representing a synchronous Swift closure passed to .NET.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct DotSwiftSyncCallback
{
    /// <summary>Opaque pointer to the retained Swift callback box (<c>Unmanaged.passRetained</c>).</summary>
    public nint Context;

    /// <summary>Pointer to the Swift <c>@convention(c)</c> synchronous invocation trampoline.</summary>
    public nint Invoke;

    /// <summary>Pointer to the Swift <c>@convention(c)</c> release trampoline that decrements the box retain count.</summary>
    public nint Release;
}

/// <summary>
/// Blittable C ABI descriptor representing an asynchronous Swift closure passed to .NET.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct DotSwiftAsyncCallback
{
    /// <summary>Opaque pointer to the retained Swift callback box (<c>Unmanaged.passRetained</c>).</summary>
    public nint Context;

    /// <summary>Pointer to the Swift <c>@convention(c)</c> asynchronous invocation trampoline returning a task box handle.</summary>
    public nint Invoke;

    /// <summary>Pointer to the Swift <c>@convention(c)</c> function cancelling an active Swift <c>Task</c> box.</summary>
    public nint CancelTask;

    /// <summary>Pointer to the Swift <c>@convention(c)</c> function releasing an active Swift <c>Task</c> box.</summary>
    public nint ReleaseTask;

    /// <summary>Pointer to the Swift <c>@convention(c)</c> release trampoline that decrements the callback box retain count.</summary>
    public nint Release;
}

/// <summary>
/// Blittable C ABI descriptor representing a Swift object implementing a <c>[SwiftProtocol]</c> reverse interface.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct DotSwiftCallbackInterface
{
    /// <summary>Opaque pointer to the retained Swift protocol box (<c>Unmanaged.passRetained</c>).</summary>
    public nint Context;

    /// <summary>Pointer to the Swift <c>@convention(c)</c> synchronous method-id dispatch trampoline, or zero if none.</summary>
    public nint InvokeSync;

    /// <summary>Pointer to the Swift <c>@convention(c)</c> asynchronous method-id dispatch trampoline, or zero if none.</summary>
    public nint InvokeAsync;

    /// <summary>Pointer to the Swift <c>@convention(c)</c> function cancelling an active Swift <c>Task</c> box.</summary>
    public nint CancelTask;

    /// <summary>Pointer to the Swift <c>@convention(c)</c> function releasing an active Swift <c>Task</c> box.</summary>
    public nint ReleaseTask;

    /// <summary>Pointer to the Swift <c>@convention(c)</c> release trampoline that decrements the protocol box retain count.</summary>
    public nint Release;
}

/// <summary>
/// Thread-safe managed lifetime owner for a retained Swift callback or reverse-interface context pointer.
/// Guarantees the Swift <c>Unmanaged</c> box is released at most once upon disposal or garbage collection.
/// </summary>
public sealed unsafe class DotSwiftCallbackHandle : IDisposable
{
    private nint _context;
    private readonly nint _releasePtr;

    /// <summary>
    /// Initializes a new instance of the <see cref="DotSwiftCallbackHandle"/> class owning <paramref name="context"/>.
    /// </summary>
    /// <param name="context">The retained opaque pointer to the Swift box.</param>
    /// <param name="releasePtr">The <c>@convention(c)</c> release trampoline pointer.</param>
    public DotSwiftCallbackHandle(nint context, nint releasePtr)
    {
        _context = context;
        _releasePtr = releasePtr;
    }

    /// <summary>
    /// Gets the live Swift context pointer, or <c>0</c> if this handle has already been released.
    /// Callers must call <see cref="GC.KeepAlive(object?)"/> after any unmanaged invocation using this pointer.
    /// </summary>
    public nint Context => Volatile.Read(ref _context);

    /// <summary>
    /// Explicitly releases the underlying Swift callback box. Safe to call multiple times concurrently.
    /// </summary>
    public void Dispose()
    {
        ReleaseCore();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Releases the underlying Swift callback box if not already disposed when collected by the GC.
    /// </summary>
    ~DotSwiftCallbackHandle()
    {
        ReleaseCore();
    }

    private void ReleaseCore()
    {
        nint ctx = Interlocked.Exchange(ref _context, 0);
        if (ctx != 0 && _releasePtr != 0)
        {
            ((delegate* unmanaged[Cdecl]<nint, void>)_releasePtr)(ctx);
        }
    }
}

/// <summary>
/// Internal interface implemented by typed synchronous callback result receivers so a single
/// <c>[UnmanagedCallersOnly]</c> result trampoline can decode Swift wire bytes before Swift releases borrowed object handles.
/// </summary>
internal interface IDotSwiftSyncResultReceiver
{
    unsafe void Receive(byte* data, int length);
}

internal sealed unsafe class DotSwiftSyncResultReceiver<T> : IDotSwiftSyncResultReceiver
{
    private readonly Func<DotSwiftBuffer, T> _decode;

    public T Result = default!;
    public Exception? DecodeException;

    public DotSwiftSyncResultReceiver(Func<DotSwiftBuffer, T> decode)
    {
        _decode = decode;
    }

    public void Receive(byte* data, int length)
    {
        try
        {
            Result = _decode(new DotSwiftBuffer(data, length));
        }
        catch (Exception ex)
        {
            DecodeException = ex;
        }
    }
}

/// <summary>
/// Internal interface implemented by typed async callback state machines so a single
/// <c>[UnmanagedCallersOnly]</c> completion trampoline can dispatch results without reflection.
/// </summary>
internal interface IDotSwiftAsyncCallbackState
{
    /// <summary>
    /// Completes the callback. For status <c>0</c>, <paramref name="payload"/> is borrowed from Swift and valid only
    /// during this call. For any other status it is owned by .NET and freed here.
    /// </summary>
    void Complete(byte status, DotSwiftBuffer payload);
}

/// <summary>
/// Thread-safe, race-free state machine bridging a single Swift <c>async</c> callback invocation
/// to a .NET <see cref="Task{TResult}"/> with cooperative <see cref="CancellationToken"/> propagation.
/// </summary>
/// <typeparam name="T">The decoded .NET result type.</typeparam>
internal sealed unsafe class DotSwiftAsyncCallbackState<T> : IDotSwiftAsyncCallbackState
{
    private readonly TaskCompletionSource<T> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly LockGate _gate = new();
    private readonly nint _cancelTaskPtr;
    private readonly nint _releaseTaskPtr;
    private readonly Func<DotSwiftBuffer, T>? _decodeResult;

    private nint _taskHandle;
    private CancellationTokenRegistration _ctr;
    private bool _attached;
    private bool _completed;

    public DotSwiftAsyncCallbackState(nint cancelTaskPtr, nint releaseTaskPtr, Func<DotSwiftBuffer, T>? decodeResult)
    {
        _cancelTaskPtr = cancelTaskPtr;
        _releaseTaskPtr = releaseTaskPtr;
        _decodeResult = decodeResult;
    }

    public Task<T> Task => _tcs.Task;

    /// <summary>
    /// Attaches the Swift task box pointer returned by <c>invoke_async</c> and wires cooperative cancellation.
    /// Handles the case where Swift completes on another thread before <c>invoke_async</c> returns.
    /// </summary>
    public void AttachTask(nint taskHandle, CancellationToken cancellationToken)
    {
        if (taskHandle == 0)
        {
            lock (_gate)
            {
                _attached = true;
            }
            return;
        }

        if (!cancellationToken.CanBeCanceled || _cancelTaskPtr == 0)
        {
            bool releaseImmediately;
            lock (_gate)
            {
                _attached = true;
                releaseImmediately = _completed;
                if (!releaseImmediately)
                {
                    _taskHandle = taskHandle;
                }
            }

            if (releaseImmediately)
            {
                ReleaseTask(taskHandle);
            }
            return;
        }

        bool alreadyCompletedBeforeRegister;
        lock (_gate)
        {
            alreadyCompletedBeforeRegister = _completed;
            if (!alreadyCompletedBeforeRegister)
            {
                _taskHandle = taskHandle;
            }
            else
            {
                _attached = true;
            }
        }

        if (alreadyCompletedBeforeRegister)
        {
            ReleaseTask(taskHandle);
            return;
        }

        var reg = cancellationToken.Register(static state => ((DotSwiftAsyncCallbackState<T>)state!).TriggerCancel(), this);

        nint handleToRelease = 0;
        bool completedDuringRegister;
        lock (_gate)
        {
            _attached = true;
            completedDuringRegister = _completed;
            if (completedDuringRegister)
            {
                handleToRelease = _taskHandle;
                _taskHandle = 0;
            }
            else
            {
                _ctr = reg;
            }
        }

        if (completedDuringRegister)
        {
            reg.Dispose();
            ReleaseTask(handleToRelease);
        }
    }

    private void TriggerCancel()
    {
        nint handle;
        lock (_gate)
        {
            if (_completed) return;
            handle = _taskHandle;
        }

        if (handle != 0 && _cancelTaskPtr != 0)
        {
            ((delegate* unmanaged[Cdecl]<nint, void>)_cancelTaskPtr)(handle);
        }
    }

    public void Complete(byte status, DotSwiftBuffer payload)
    {
        CancellationTokenRegistration ctrToDispose = default;
        nint handleToRelease = 0;
        bool shouldCleanup;

        lock (_gate)
        {
            _completed = true;
            shouldCleanup = _attached;
            if (shouldCleanup)
            {
                ctrToDispose = _ctr;
                _ctr = default;
                handleToRelease = _taskHandle;
                _taskHandle = 0;
            }
        }

        if (shouldCleanup)
        {
            // Dispose waits until any in-flight TriggerCancel invocation completes,
            // guaranteeing ReleaseTask cannot race with TriggerCancel.
            ctrToDispose.Dispose();
            ReleaseTask(handleToRelease);
        }

        if (status == 2)
        {
            DotSwiftBuffer.Free(payload);
            _tcs.TrySetCanceled();
            return;
        }

        if (status != 0)
        {
            var ex = DotSwiftCallbackRuntime.DecodeSwiftError(status, payload);
            _tcs.TrySetException(ex);
            return;
        }

        // Success payloads are borrowed from Swift for the duration of this call and must not be freed here.
        try
        {
            T result = _decodeResult is not null ? _decodeResult(payload) : default!;
            _tcs.TrySetResult(result);
        }
        catch (Exception ex)
        {
            _tcs.TrySetException(ex);
        }
    }

    private void ReleaseTask(nint taskHandle)
    {
        if (taskHandle != 0 && _releaseTaskPtr != 0)
        {
            ((delegate* unmanaged[Cdecl]<nint, void>)_releaseTaskPtr)(taskHandle);
        }
    }

    private sealed class LockGate;
}

/// <summary>
/// NativeAOT C ABI runtime helpers for invoking Swift synchronous callbacks, asynchronous callbacks,
/// and reverse-interface (<c>[SwiftProtocol]</c>) methods from .NET.
/// </summary>
public static unsafe class DotSwiftCallbackRuntime
{
    /// <summary>
    /// Allocates an unmanaged byte buffer of <paramref name="length"/> bytes on the .NET native heap
    /// so Swift callbacks can hand encoded errors to .NET, which reads and frees them.
    /// </summary>
    /// <param name="length">The number of bytes to allocate.</param>
    /// <returns>An owned <see cref="DotSwiftBuffer"/>, or an empty buffer if <paramref name="length"/> is non-positive.</returns>
    public static DotSwiftBuffer AllocBuffer(int length)
    {
        if (length <= 0) return default;
        return new DotSwiftBuffer((byte*)NativeMemory.Alloc((nuint)length), length);
    }

    /// <summary>
    /// Decodes a Swift callback error status and payload into a .NET <see cref="Exception"/>
    /// (<see cref="OperationCanceledException"/> for status <c>2</c>, or <see cref="DotSwiftException"/> otherwise),
    /// always releasing <paramref name="errorBuffer"/>.
    /// </summary>
    /// <param name="status">The non-zero callback status byte (<c>1</c> = error, <c>2</c> = cancelled).</param>
    /// <param name="errorBuffer">The native error payload buffer allocated via <see cref="AllocBuffer"/>.</param>
    /// <returns>The decoded managed <see cref="Exception"/>.</returns>
    public static Exception DecodeSwiftError(byte status, DotSwiftBuffer errorBuffer)
    {
        try
        {
            if (status == 2)
            {
                return new OperationCanceledException("Swift callback was cancelled.");
            }

            if (errorBuffer.Data is null || errorBuffer.Length <= 0)
            {
                return new DotSwiftException("Swift.Error", "Unknown Swift callback error.");
            }

            var reader = new DotSwiftWireReader(errorBuffer.Data, errorBuffer.Length);
            string typeName = reader.ReadString();
            string message = reader.ReadString();
            string stackTrace = reader.ReadString();
            return new DotSwiftException(typeName, message, stackTrace);
        }
        finally
        {
            DotSwiftBuffer.Free(errorBuffer);
        }
    }

    /// <summary>
    /// Invokes a value-returning synchronous Swift closure trampoline, decoding the wire payload synchronously
    /// inside Swift's borrow scope before Swift releases any borrowed object handles, and throwing
    /// <see cref="DotSwiftException"/> or <see cref="OperationCanceledException"/> if the Swift closure throws.
    /// </summary>
    /// <typeparam name="T">The decoded .NET return type.</typeparam>
    /// <param name="handle">The managed handle retaining the Swift callback box.</param>
    /// <param name="invokePtr">The Swift <c>@convention(c)</c> synchronous invocation trampoline pointer.</param>
    /// <param name="argsData">Pointer to the serialized wire argument bytes, or <see langword="null"/> if no arguments.</param>
    /// <param name="argsLen">Length of <paramref name="argsData"/> in bytes.</param>
    /// <param name="decodeResult">Decoder invoked inside Swift's borrow scope to deserialize the wire return payload.</param>
    /// <param name="argsDelivered">
    /// Optional flag set to <see langword="true"/> immediately before Swift is entered. While it stays <see langword="false"/>,
    /// Swift never saw the arguments and the caller still owns any object handles serialized into them.
    /// </param>
    /// <returns>The decoded return value produced by the Swift closure.</returns>
    /// <exception cref="ObjectDisposedException">Thrown when <paramref name="handle"/> has already been released.</exception>
    /// <exception cref="DotSwiftException">Thrown when the Swift closure throws an error.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the Swift closure throws <c>CancellationError</c>.</exception>
    public static T InvokeSync<T>(
        DotSwiftCallbackHandle handle,
        nint invokePtr,
        byte* argsData,
        int argsLen,
        Func<DotSwiftBuffer, T> decodeResult,
        bool* argsDelivered = null)
    {
        nint ctx = handle.Context;
        if (ctx == 0) throw new ObjectDisposedException("SwiftCallback");

        var receiver = new DotSwiftSyncResultReceiver<T>(decodeResult);
        var receiverHandle = GCHandle.Alloc(receiver);
        delegate* unmanaged[Cdecl]<nint, byte*, int, void> resultPtr = &OnSyncResult;
        DotSwiftBuffer error = default;
        byte status = 0;

        try
        {
            if (argsDelivered is not null) *argsDelivered = true;
            ((delegate* unmanaged[Cdecl]<nint, byte*, int, nint, nint, byte*, DotSwiftBuffer*, void>)invokePtr)(
                ctx, argsData, argsLen, GCHandle.ToIntPtr(receiverHandle), (nint)resultPtr, &status, &error);
            GC.KeepAlive(handle);
        }
        finally
        {
            receiverHandle.Free();
        }

        if (status != 0)
        {
            throw DecodeSwiftError(status, error);
        }

        DotSwiftBuffer.Free(error);
        if (receiver.DecodeException is not null)
        {
            ExceptionDispatchInfo.Throw(receiver.DecodeException);
        }

        return receiver.Result;
    }

    /// <summary>
    /// Invokes a void-returning synchronous Swift closure trampoline, throwing <see cref="DotSwiftException"/>
    /// or <see cref="OperationCanceledException"/> if the Swift closure throws.
    /// </summary>
    /// <param name="handle">The managed handle retaining the Swift callback box.</param>
    /// <param name="invokePtr">The Swift <c>@convention(c)</c> synchronous invocation trampoline pointer.</param>
    /// <param name="argsData">Pointer to the serialized wire argument bytes, or <see langword="null"/> if no arguments.</param>
    /// <param name="argsLen">Length of <paramref name="argsData"/> in bytes.</param>
    /// <param name="argsDelivered">
    /// Optional flag set to <see langword="true"/> immediately before Swift is entered. While it stays <see langword="false"/>,
    /// Swift never saw the arguments and the caller still owns any object handles serialized into them.
    /// </param>
    /// <exception cref="ObjectDisposedException">Thrown when <paramref name="handle"/> has already been released.</exception>
    /// <exception cref="DotSwiftException">Thrown when the Swift closure throws an error.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the Swift closure throws <c>CancellationError</c>.</exception>
    public static void InvokeSyncVoid(
        DotSwiftCallbackHandle handle,
        nint invokePtr,
        byte* argsData,
        int argsLen,
        bool* argsDelivered = null)
    {
        nint ctx = handle.Context;
        if (ctx == 0) throw new ObjectDisposedException("SwiftCallback");

        DotSwiftBuffer error = default;
        byte status = 0;

        if (argsDelivered is not null) *argsDelivered = true;
        ((delegate* unmanaged[Cdecl]<nint, byte*, int, nint, nint, byte*, DotSwiftBuffer*, void>)invokePtr)(
            ctx, argsData, argsLen, 0, 0, &status, &error);
        GC.KeepAlive(handle);

        if (status != 0)
        {
            throw DecodeSwiftError(status, error);
        }

        DotSwiftBuffer.Free(error);
    }

    /// <summary>
    /// Invokes a value-returning synchronous method or property getter on a Swift reverse-interface implementation,
    /// decoding the wire payload synchronously inside Swift's borrow scope.
    /// </summary>
    /// <typeparam name="T">The decoded .NET return type.</typeparam>
    /// <param name="handle">The managed handle retaining the Swift protocol box.</param>
    /// <param name="invokeSyncPtr">The Swift <c>@convention(c)</c> synchronous method-id dispatch trampoline pointer.</param>
    /// <param name="methodId">The generated dispatch identifier of the protocol member to invoke.</param>
    /// <param name="argsData">Pointer to the serialized wire argument bytes, or <see langword="null"/> if no arguments.</param>
    /// <param name="argsLen">Length of <paramref name="argsData"/> in bytes.</param>
    /// <param name="decodeResult">Decoder invoked inside Swift's borrow scope to deserialize the wire return payload.</param>
    /// <param name="argsDelivered">
    /// Optional flag set to <see langword="true"/> immediately before Swift is entered. While it stays <see langword="false"/>,
    /// Swift never saw the arguments and the caller still owns any object handles serialized into them.
    /// </param>
    /// <returns>The decoded return value produced by the Swift protocol implementation.</returns>
    /// <exception cref="ObjectDisposedException">Thrown when <paramref name="handle"/> has already been released.</exception>
    /// <exception cref="DotSwiftException">Thrown when the Swift implementation throws an error.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the Swift implementation throws <c>CancellationError</c>.</exception>
    public static T InvokeInterfaceSync<T>(
        DotSwiftCallbackHandle handle,
        nint invokeSyncPtr,
        int methodId,
        byte* argsData,
        int argsLen,
        Func<DotSwiftBuffer, T> decodeResult,
        bool* argsDelivered = null)
    {
        nint ctx = handle.Context;
        if (ctx == 0) throw new ObjectDisposedException("SwiftCallbackInterface");

        var receiver = new DotSwiftSyncResultReceiver<T>(decodeResult);
        var receiverHandle = GCHandle.Alloc(receiver);
        delegate* unmanaged[Cdecl]<nint, byte*, int, void> resultPtr = &OnSyncResult;
        DotSwiftBuffer error = default;
        byte status = 0;

        try
        {
            if (argsDelivered is not null) *argsDelivered = true;
            ((delegate* unmanaged[Cdecl]<nint, int, byte*, int, nint, nint, byte*, DotSwiftBuffer*, void>)invokeSyncPtr)(
                ctx, methodId, argsData, argsLen, GCHandle.ToIntPtr(receiverHandle), (nint)resultPtr, &status, &error);
            GC.KeepAlive(handle);
        }
        finally
        {
            receiverHandle.Free();
        }

        if (status != 0)
        {
            throw DecodeSwiftError(status, error);
        }

        DotSwiftBuffer.Free(error);
        if (receiver.DecodeException is not null)
        {
            ExceptionDispatchInfo.Throw(receiver.DecodeException);
        }

        return receiver.Result;
    }

    /// <summary>
    /// Invokes a void-returning synchronous method or property setter on a Swift reverse-interface implementation.
    /// </summary>
    /// <param name="handle">The managed handle retaining the Swift protocol box.</param>
    /// <param name="invokeSyncPtr">The Swift <c>@convention(c)</c> synchronous method-id dispatch trampoline pointer.</param>
    /// <param name="methodId">The generated dispatch identifier of the protocol member to invoke.</param>
    /// <param name="argsData">Pointer to the serialized wire argument bytes, or <see langword="null"/> if no arguments.</param>
    /// <param name="argsLen">Length of <paramref name="argsData"/> in bytes.</param>
    /// <param name="argsDelivered">
    /// Optional flag set to <see langword="true"/> immediately before Swift is entered. While it stays <see langword="false"/>,
    /// Swift never saw the arguments and the caller still owns any object handles serialized into them.
    /// </param>
    /// <exception cref="ObjectDisposedException">Thrown when <paramref name="handle"/> has already been released.</exception>
    /// <exception cref="DotSwiftException">Thrown when the Swift implementation throws an error.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the Swift implementation throws <c>CancellationError</c>.</exception>
    public static void InvokeInterfaceSyncVoid(
        DotSwiftCallbackHandle handle,
        nint invokeSyncPtr,
        int methodId,
        byte* argsData,
        int argsLen,
        bool* argsDelivered = null)
    {
        nint ctx = handle.Context;
        if (ctx == 0) throw new ObjectDisposedException("SwiftCallbackInterface");

        DotSwiftBuffer error = default;
        byte status = 0;

        if (argsDelivered is not null) *argsDelivered = true;
        ((delegate* unmanaged[Cdecl]<nint, int, byte*, int, nint, nint, byte*, DotSwiftBuffer*, void>)invokeSyncPtr)(
            ctx, methodId, argsData, argsLen, 0, 0, &status, &error);
        GC.KeepAlive(handle);

        if (status != 0)
        {
            throw DecodeSwiftError(status, error);
        }

        DotSwiftBuffer.Free(error);
    }

    /// <summary>
    /// Invokes an asynchronous Swift closure trampoline and bridges its completion and cancellation to a <see cref="Task{TResult}"/>.
    /// </summary>
    /// <typeparam name="T">The decoded .NET result type.</typeparam>
    /// <param name="handle">The managed handle retaining the Swift callback box.</param>
    /// <param name="invokePtr">The Swift <c>@convention(c)</c> asynchronous invocation trampoline pointer.</param>
    /// <param name="cancelTaskPtr">Pointer to the Swift function that cancels the spawned <c>Task</c> box.</param>
    /// <param name="releaseTaskPtr">Pointer to the Swift function that releases the spawned <c>Task</c> box.</param>
    /// <param name="argsData">Pointer to the serialized wire argument bytes, or <see langword="null"/> if no arguments.</param>
    /// <param name="argsLen">Length of <paramref name="argsData"/> in bytes.</param>
    /// <param name="cancellationToken">Token observed to cancel the underlying Swift <c>Task</c>.</param>
    /// <param name="decodeResult">Optional decoder for the returned wire payload, or <see langword="null"/> for void async callbacks.</param>
    /// <param name="argsDelivered">
    /// Optional flag set to <see langword="true"/> immediately before Swift is entered. While it stays <see langword="false"/>,
    /// Swift never saw the arguments and the caller still owns any object handles serialized into them.
    /// </param>
    /// <returns>A <see cref="Task{TResult}"/> completing with the Swift closure's result, cancellation, or error.</returns>
    public static Task<T> InvokeAsync<T>(
        DotSwiftCallbackHandle handle,
        nint invokePtr,
        nint cancelTaskPtr,
        nint releaseTaskPtr,
        byte* argsData,
        int argsLen,
        CancellationToken cancellationToken,
        Func<DotSwiftBuffer, T>? decodeResult,
        bool* argsDelivered = null)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(cancellationToken);
        }

        nint ctx = handle.Context;
        if (ctx == 0)
        {
            return Task.FromException<T>(new ObjectDisposedException("SwiftCallback"));
        }

        var state = new DotSwiftAsyncCallbackState<T>(cancelTaskPtr, releaseTaskPtr, decodeResult);
        nint completionCtx = GCHandle.ToIntPtr(GCHandle.Alloc(state));
        delegate* unmanaged[Cdecl]<nint, byte, DotSwiftBuffer, void> completePtr = &OnAsyncComplete;

        if (argsDelivered is not null) *argsDelivered = true;
        nint taskHandle = ((delegate* unmanaged[Cdecl]<nint, byte*, int, nint, nint, nint>)invokePtr)(
            ctx, argsData, argsLen, completionCtx, (nint)completePtr);
        GC.KeepAlive(handle);

        state.AttachTask(taskHandle, cancellationToken);
        return state.Task;
    }

    /// <summary>
    /// Invokes a void-returning asynchronous Swift closure trampoline and bridges its completion and cancellation to a <see cref="Task"/>.
    /// </summary>
    /// <param name="handle">The managed handle retaining the Swift callback box.</param>
    /// <param name="invokePtr">The Swift <c>@convention(c)</c> asynchronous invocation trampoline pointer.</param>
    /// <param name="cancelTaskPtr">Pointer to the Swift function that cancels the spawned <c>Task</c> box.</param>
    /// <param name="releaseTaskPtr">Pointer to the Swift function that releases the spawned <c>Task</c> box.</param>
    /// <param name="argsData">Pointer to the serialized wire argument bytes, or <see langword="null"/> if no arguments.</param>
    /// <param name="argsLen">Length of <paramref name="argsData"/> in bytes.</param>
    /// <param name="cancellationToken">Token observed to cancel the underlying Swift <c>Task</c>.</param>
    /// <param name="argsDelivered">
    /// Optional flag set to <see langword="true"/> immediately before Swift is entered. While it stays <see langword="false"/>,
    /// Swift never saw the arguments and the caller still owns any object handles serialized into them.
    /// </param>
    /// <returns>A <see cref="Task"/> completing when the Swift closure finishes, cancels, or throws.</returns>
    public static Task InvokeAsyncVoid(
        DotSwiftCallbackHandle handle,
        nint invokePtr,
        nint cancelTaskPtr,
        nint releaseTaskPtr,
        byte* argsData,
        int argsLen,
        CancellationToken cancellationToken,
        bool* argsDelivered = null)
        => InvokeAsync<byte>(handle, invokePtr, cancelTaskPtr, releaseTaskPtr, argsData, argsLen, cancellationToken, decodeResult: null, argsDelivered);

    /// <summary>
    /// Invokes an asynchronous method on a Swift reverse-interface implementation returning <see cref="Task{TResult}"/>.
    /// </summary>
    /// <typeparam name="T">The decoded .NET result type.</typeparam>
    /// <param name="handle">The managed handle retaining the Swift protocol box.</param>
    /// <param name="invokeAsyncPtr">The Swift <c>@convention(c)</c> asynchronous method-id dispatch trampoline pointer.</param>
    /// <param name="cancelTaskPtr">Pointer to the Swift function that cancels the spawned <c>Task</c> box.</param>
    /// <param name="releaseTaskPtr">Pointer to the Swift function that releases the spawned <c>Task</c> box.</param>
    /// <param name="methodId">The generated async dispatch identifier of the protocol method to invoke.</param>
    /// <param name="argsData">Pointer to the serialized wire argument bytes, or <see langword="null"/> if no arguments.</param>
    /// <param name="argsLen">Length of <paramref name="argsData"/> in bytes.</param>
    /// <param name="cancellationToken">Token observed to cancel the underlying Swift <c>Task</c>.</param>
    /// <param name="decodeResult">Optional decoder for the returned wire payload, or <see langword="null"/> for void async methods.</param>
    /// <param name="argsDelivered">
    /// Optional flag set to <see langword="true"/> immediately before Swift is entered. While it stays <see langword="false"/>,
    /// Swift never saw the arguments and the caller still owns any object handles serialized into them.
    /// </param>
    /// <returns>A <see cref="Task{TResult}"/> completing with the Swift method's result, cancellation, or error.</returns>
    public static Task<T> InvokeInterfaceAsync<T>(
        DotSwiftCallbackHandle handle,
        nint invokeAsyncPtr,
        nint cancelTaskPtr,
        nint releaseTaskPtr,
        int methodId,
        byte* argsData,
        int argsLen,
        CancellationToken cancellationToken,
        Func<DotSwiftBuffer, T>? decodeResult,
        bool* argsDelivered = null)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(cancellationToken);
        }

        nint ctx = handle.Context;
        if (ctx == 0)
        {
            return Task.FromException<T>(new ObjectDisposedException("SwiftCallbackInterface"));
        }

        var state = new DotSwiftAsyncCallbackState<T>(cancelTaskPtr, releaseTaskPtr, decodeResult);
        nint completionCtx = GCHandle.ToIntPtr(GCHandle.Alloc(state));
        delegate* unmanaged[Cdecl]<nint, byte, DotSwiftBuffer, void> completePtr = &OnAsyncComplete;

        if (argsDelivered is not null) *argsDelivered = true;
        nint taskHandle = ((delegate* unmanaged[Cdecl]<nint, int, byte*, int, nint, nint, nint>)invokeAsyncPtr)(
            ctx, methodId, argsData, argsLen, completionCtx, (nint)completePtr);
        GC.KeepAlive(handle);

        state.AttachTask(taskHandle, cancellationToken);
        return state.Task;
    }

    /// <summary>
    /// Invokes a void-returning asynchronous method on a Swift reverse-interface implementation.
    /// </summary>
    /// <param name="handle">The managed handle retaining the Swift protocol box.</param>
    /// <param name="invokeAsyncPtr">The Swift <c>@convention(c)</c> asynchronous method-id dispatch trampoline pointer.</param>
    /// <param name="cancelTaskPtr">Pointer to the Swift function that cancels the spawned <c>Task</c> box.</param>
    /// <param name="releaseTaskPtr">Pointer to the Swift function that releases the spawned <c>Task</c> box.</param>
    /// <param name="methodId">The generated async dispatch identifier of the protocol method to invoke.</param>
    /// <param name="argsData">Pointer to the serialized wire argument bytes, or <see langword="null"/> if no arguments.</param>
    /// <param name="argsLen">Length of <paramref name="argsData"/> in bytes.</param>
    /// <param name="cancellationToken">Token observed to cancel the underlying Swift <c>Task</c>.</param>
    /// <param name="argsDelivered">
    /// Optional flag set to <see langword="true"/> immediately before Swift is entered. While it stays <see langword="false"/>,
    /// Swift never saw the arguments and the caller still owns any object handles serialized into them.
    /// </param>
    /// <returns>A <see cref="Task"/> completing when the Swift method finishes, cancels, or throws.</returns>
    public static Task InvokeInterfaceAsyncVoid(
        DotSwiftCallbackHandle handle,
        nint invokeAsyncPtr,
        nint cancelTaskPtr,
        nint releaseTaskPtr,
        int methodId,
        byte* argsData,
        int argsLen,
        CancellationToken cancellationToken,
        bool* argsDelivered = null)
        => InvokeInterfaceAsync<byte>(handle, invokeAsyncPtr, cancelTaskPtr, releaseTaskPtr, methodId, argsData, argsLen, cancellationToken, decodeResult: null, argsDelivered);

    /// <summary>
    /// Reads a <see cref="DotSwiftSyncCallback"/> encoded as 3 little-endian 64-bit pointer integers from <paramref name="reader"/>.
    /// </summary>
    /// <param name="reader">The binary wire reader positioned at the encoded callback descriptor.</param>
    /// <returns>The decoded <see cref="DotSwiftSyncCallback"/>.</returns>
    public static DotSwiftSyncCallback ReadSyncCallback(ref DotSwiftWireReader reader)
        => new()
        {
            Context = (nint)reader.ReadInt64(),
            Invoke = (nint)reader.ReadInt64(),
            Release = (nint)reader.ReadInt64()
        };

    /// <summary>
    /// Reads a <see cref="DotSwiftAsyncCallback"/> encoded as 5 little-endian 64-bit pointer integers from <paramref name="reader"/>.
    /// </summary>
    /// <param name="reader">The binary wire reader positioned at the encoded callback descriptor.</param>
    /// <returns>The decoded <see cref="DotSwiftAsyncCallback"/>.</returns>
    public static DotSwiftAsyncCallback ReadAsyncCallback(ref DotSwiftWireReader reader)
        => new()
        {
            Context = (nint)reader.ReadInt64(),
            Invoke = (nint)reader.ReadInt64(),
            CancelTask = (nint)reader.ReadInt64(),
            ReleaseTask = (nint)reader.ReadInt64(),
            Release = (nint)reader.ReadInt64()
        };

    /// <summary>
    /// Reads a <see cref="DotSwiftCallbackInterface"/> encoded as 6 little-endian 64-bit pointer integers from <paramref name="reader"/>.
    /// </summary>
    /// <param name="reader">The binary wire reader positioned at the encoded reverse-interface descriptor.</param>
    /// <returns>The decoded <see cref="DotSwiftCallbackInterface"/>.</returns>
    public static DotSwiftCallbackInterface ReadCallbackInterface(ref DotSwiftWireReader reader)
        => new()
        {
            Context = (nint)reader.ReadInt64(),
            InvokeSync = (nint)reader.ReadInt64(),
            InvokeAsync = (nint)reader.ReadInt64(),
            CancelTask = (nint)reader.ReadInt64(),
            ReleaseTask = (nint)reader.ReadInt64(),
            Release = (nint)reader.ReadInt64()
        };

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnSyncResult(nint resultContext, byte* data, int length)
    {
        if (resultContext == 0) return;

        var gcHandle = GCHandle.FromIntPtr(resultContext);
        if (gcHandle.Target is IDotSwiftSyncResultReceiver receiver)
        {
            receiver.Receive(data, length);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnAsyncComplete(nint completionContext, byte status, DotSwiftBuffer payload)
    {
        if (completionContext == 0)
        {
            FreeIfOwned(status, payload);
            return;
        }

        var gcHandle = GCHandle.FromIntPtr(completionContext);
        var state = (IDotSwiftAsyncCallbackState?)gcHandle.Target;
        gcHandle.Free();

        if (state is null)
        {
            FreeIfOwned(status, payload);
            return;
        }

        state.Complete(status, payload);
    }

    /// <summary>Frees an async completion payload unless it is a success payload, which Swift still owns.</summary>
    private static void FreeIfOwned(byte status, DotSwiftBuffer payload)
    {
        if (status != 0) DotSwiftBuffer.Free(payload);
    }
}
