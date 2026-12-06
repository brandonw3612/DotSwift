using System.Runtime.InteropServices;

namespace DotSwift.Runtime;

/// <summary>
/// Manages <see cref="GCHandle"/> lifetimes for stateful .NET objects exposed to Swift as reference-type handles.
/// </summary>
public static class DotSwiftObjectHandle
{
    /// <summary>
    /// Allocates a strong <see cref="GCHandle"/> for <paramref name="instance"/> and returns its opaque pointer.
    /// </summary>
    /// <param name="instance">The .NET object instance to pin via a <see cref="GCHandle"/>.</param>
    /// <returns>An opaque pointer representing the allocated <see cref="GCHandle"/>.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="instance"/> is <see langword="null"/>.
    /// </exception>
    public static nint Alloc(object instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return GCHandle.ToIntPtr(GCHandle.Alloc(instance));
    }

    /// <summary>
    /// Retrieves the target object referenced by <paramref name="handle"/>.
    /// </summary>
    /// <param name="handle">The opaque pointer to a <see cref="GCHandle"/> allocated by <see cref="Alloc"/>.</param>
    /// <param name="typeName">
    /// The .NET type name reported in <see cref="ObjectDisposedException"/> when the handle is invalid.
    /// </param>
    /// <returns>The target object referenced by <paramref name="handle"/>.</returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown when <paramref name="handle"/> is zero or no longer references a live target object.
    /// </exception>
    public static object GetTarget(nint handle, string typeName)
    {
        if (handle == 0) throw new ObjectDisposedException(typeName);

        var gcHandle = GCHandle.FromIntPtr(handle);
        if (gcHandle.Target is { } target)
        {
            return target;
        }

        throw new ObjectDisposedException(typeName);
    }

    /// <summary>
    /// Retrieves the target object referenced by <paramref name="handle"/> as an instance of <typeparamref name="T"/>.
    /// </summary>
    /// <param name="handle">The opaque pointer to a <see cref="GCHandle"/> allocated by <see cref="Alloc"/>.</param>
    /// <typeparam name="T">The expected reference type of the target object.</typeparam>
    /// <returns>The target object cast to <typeparamref name="T"/>.</returns>
    /// <exception cref="ObjectDisposedException">Thrown when <paramref name="handle"/> is zero.</exception>
    /// <exception cref="InvalidCastException">
    /// Thrown when the handle target is <see langword="null"/> or is not an instance of <typeparamref name="T"/>.
    /// </exception>
    public static T Get<T>(nint handle) where T : class
    {
        if (handle == 0) throw new ObjectDisposedException(typeof(T).Name);

        var gcHandle = GCHandle.FromIntPtr(handle);
        if (gcHandle.Target is T typedTarget)
        {
            return typedTarget;
        }

        throw new InvalidCastException(
            $"DotSwift object handle does not reference an instance of '{typeof(T).FullName}'.");
    }

    /// <summary>
    /// Explicitly disposes the target if it implements <see cref="IDisposable"/>
    /// and always frees its <see cref="GCHandle"/>.
    /// Exceptions thrown by <see cref="IDisposable.Dispose"/> propagate to the caller.
    /// Does nothing if <paramref name="handle"/> is zero.
    /// </summary>
    /// <param name="handle">The opaque pointer to the <see cref="GCHandle"/> to dispose and release.</param>
    public static void DisposeAndRelease(nint handle)
    {
        if (handle == 0) return;

        var gcHandle = GCHandle.FromIntPtr(handle);
        try
        {
            if (gcHandle.Target is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
        finally
        {
            gcHandle.Free();
        }
    }

    /// <summary>
    /// Frees the <see cref="GCHandle"/> from Swift <c>deinit</c> without invoking <see cref="IDisposable.Dispose"/>.
    /// Does nothing if <paramref name="handle"/> is zero.
    /// </summary>
    /// <param name="handle">The opaque pointer to the <see cref="GCHandle"/> to release.</param>
    public static void Release(nint handle)
    {
        if (handle == 0) return;

        var gcHandle = GCHandle.FromIntPtr(handle);
        gcHandle.Free();
    }
}
