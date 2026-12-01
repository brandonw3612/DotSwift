using System.Runtime.InteropServices;

namespace DotSwift.Wire;

/// <summary>
/// Owned native byte buffer transferred across the C ABI boundary.
/// </summary>
/// <param name="data">Pointer to the native heap allocation, or <see langword="null"/> for an empty buffer.</param>
/// <param name="length">Length of the valid payload in bytes.</param>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct DotSwiftBuffer(byte* data, int length)
{
    /// <summary>
    /// Pointer to the native byte buffer allocated on the unmanaged heap.
    /// </summary>
    public byte* Data = data;

    /// <summary>
    /// Length of the serialized payload in bytes.
    /// </summary>
    public int Length = length;

    /// <summary>
    /// Frees the unmanaged memory owned by <paramref name="buffer"/>.
    /// Does nothing if <see cref="Data"/> is <see langword="null"/>.
    /// </summary>
    /// <param name="buffer">The buffer whose native memory allocation should be released.</param>
    public static void Free(DotSwiftBuffer buffer)
    {
        if (buffer.Data is null) return;
        
        NativeMemory.Free(buffer.Data);
    }
}
