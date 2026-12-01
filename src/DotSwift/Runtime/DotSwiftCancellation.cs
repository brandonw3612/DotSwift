using System.Runtime.InteropServices;

namespace DotSwift.Runtime;

/// <summary>
/// Manages <see cref="CancellationTokenSource"/> handles bridged to Swift structured concurrency.
/// Lifetime is owned by Swift ARC via <see cref="Create"/>, <see cref="Cancel"/>, and <see cref="Release"/>.
/// </summary>
public static class DotSwiftCancellation
{
    /// <summary>
    /// Creates a new <see cref="CancellationTokenSource"/> and allocates a <see cref="GCHandle"/> for use by Swift.
    /// </summary>
    /// <returns>An opaque handle to the newly created <see cref="CancellationTokenSource"/>.</returns>
    public static nint Create()
    {
        var tokenSource = new CancellationTokenSource();
        return GCHandle.ToIntPtr(GCHandle.Alloc(tokenSource));
    }

    /// <summary>
    /// Gets the <see cref="CancellationToken"/> associated with <paramref name="handle"/>.
    /// </summary>
    /// <param name="handle">An opaque handle previously returned by <see cref="Create"/>.</param>
    /// <returns>
    /// The <see cref="CancellationToken"/> associated with the handle,
    /// or <see cref="CancellationToken.None"/> if <paramref name="handle"/> is zero
    /// or does not reference a <see cref="CancellationTokenSource"/>.
    /// </returns>
    public static CancellationToken GetToken(nint handle)
    {
        if (handle == 0) return CancellationToken.None;

        var gcHandle = GCHandle.FromIntPtr(handle);
        return gcHandle.Target is CancellationTokenSource tokenSource
            ? tokenSource.Token
            : CancellationToken.None;
    }

    /// <summary>
    /// Triggers cancellation on the <see cref="CancellationTokenSource"/> associated with <paramref name="handle"/>.
    /// Does nothing if <paramref name="handle"/> is zero or the token source has already been disposed.
    /// </summary>
    /// <param name="handle">An opaque handle previously returned by <see cref="Create"/>.</param>
    public static void Cancel(nint handle)
    {
        if (handle == 0) return;

        var gcHandle = GCHandle.FromIntPtr(handle);
        if (gcHandle.Target is not CancellationTokenSource tokenSource) return;

        try
        {
            tokenSource.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Ignore if already disposed.
        }
    }

    /// <summary>
    /// Disposes the <see cref="CancellationTokenSource"/> associated with <paramref name="handle"/>
    /// and frees its <see cref="GCHandle"/>.
    /// Does nothing if <paramref name="handle"/> is zero.
    /// </summary>
    /// <param name="handle">An opaque handle previously returned by <see cref="Create"/>.</param>
    public static void Release(nint handle)
    {
        if (handle == 0) return;

        var gcHandle = GCHandle.FromIntPtr(handle);
        if (gcHandle.Target is CancellationTokenSource tokenSource)
        {
            tokenSource.Dispose();
        }
        gcHandle.Free();
    }
}
