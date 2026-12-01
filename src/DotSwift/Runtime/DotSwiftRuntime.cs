using System.Runtime.InteropServices;
using System.Text;

namespace DotSwift.Runtime;

/// <summary>
/// NativeAOT C ABI string marshaling helpers used by DotSwift-generated bridge code.
/// </summary>
public static unsafe class DotSwiftRuntime
{
    /// <summary>
    /// Allocates a null-terminated UTF-8 buffer on the native heap for returning strings to Swift.
    /// Swift must release the returned pointer by calling the generated <c>*_free_string</c> export.
    /// </summary>
    /// <param name="value">The managed string to encode as UTF-8, or <see langword="null"/>.</param>
    /// <returns>
    /// A pointer to a null-terminated UTF-8 buffer on the native heap,
    /// or <see langword="null"/> if <paramref name="value"/> is <see langword="null"/>.
    /// </returns>
    public static byte* AllocUtf8(string? value)
    {
        if (value is null) return null;

        int byteCount = Encoding.UTF8.GetByteCount(value);
        byte* buffer = (byte*)NativeMemory.Alloc((nuint)(byteCount + 1));
        int bytesWritten = Encoding.UTF8.GetBytes(value.AsSpan(), new Span<byte>(buffer, byteCount));
        buffer[bytesWritten] = 0;
        return buffer;
    }

    /// <summary>
    /// Reads a null-terminated UTF-8 C string passed from Swift into a managed <see cref="string"/>.
    /// </summary>
    /// <param name="pointer">A pointer to a null-terminated UTF-8 C string, or <see langword="null"/>.</param>
    /// <returns>
    /// The decoded managed string, or <see cref="string.Empty"/>
    /// if <paramref name="pointer"/> is <see langword="null"/>.
    /// </returns>
    public static string ReadUtf8(byte* pointer)
    {
        if (pointer is null) return string.Empty;
        
        return Marshal.PtrToStringUTF8((nint)pointer) ?? string.Empty;
    }

    /// <summary>
    /// Frees a native UTF-8 buffer previously allocated by <see cref="AllocUtf8"/>.
    /// Does nothing if <paramref name="pointer"/> is <see langword="null"/>.
    /// </summary>
    /// <param name="pointer">A pointer to a UTF-8 buffer previously allocated by <see cref="AllocUtf8"/>.</param>
    public static void FreeUtf8(byte* pointer)
    {
        if (pointer is null) return;
        
        NativeMemory.Free(pointer);
    }
}
