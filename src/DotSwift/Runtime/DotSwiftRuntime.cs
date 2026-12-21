using System.Runtime.InteropServices;
using System.Text;
using DotSwift.Wire;

namespace DotSwift.Runtime;

/// <summary>
/// NativeAOT C ABI string marshaling helpers used by DotSwift-generated bridge code.
/// </summary>
public static unsafe class DotSwiftRuntime
{
    /// <summary>
    /// Allocates a length-prefixed UTF-8 <see cref="DotSwiftBuffer"/> on the native heap for returning
    /// non-nullable strings to Swift without NUL truncation.
    /// Swift must release the returned buffer by calling the generated <c>*_free_buffer</c> export.
    /// </summary>
    /// <param name="value">The managed string to encode as UTF-8.</param>
    /// <returns>
    /// A <see cref="DotSwiftBuffer"/> containing the UTF-8 bytes and exact byte length,
    /// or a zero-length default buffer when <paramref name="value"/> is empty.
    /// </returns>
    /// <exception cref="NullReferenceException">
    /// Thrown when <paramref name="value"/> is <see langword="null"/>.
    /// </exception>
    public static DotSwiftBuffer AllocUtf8Buffer(string value)
    {
        if (value is null)
        {
            throw new NullReferenceException("Cannot marshal null for a non-nullable string.");
        }

        if (value.Length == 0)
        {
            return default;
        }

        int byteCount = Encoding.UTF8.GetByteCount(value);
        byte* buffer = (byte*)NativeMemory.Alloc((nuint)byteCount);
        Encoding.UTF8.GetBytes(value.AsSpan(), new Span<byte>(buffer, byteCount));
        return new DotSwiftBuffer(buffer, byteCount);
    }

    /// <summary>
    /// Reads a length-prefixed UTF-8 byte sequence passed from Swift into a managed <see cref="string"/>,
    /// preserving embedded NUL (<c>'\0'</c>) characters losslessly.
    /// </summary>
    /// <param name="data">Pointer to UTF-8 bytes, or <see langword="null"/> when empty.</param>
    /// <param name="length">Exact UTF-8 byte length.</param>
    /// <returns>
    /// The decoded managed string, or <see cref="string.Empty"/> when <paramref name="length"/> is zero or negative.
    /// </returns>
    public static string ReadUtf8(byte* data, int length)
    {
        if (length <= 0 || data is null)
        {
            return string.Empty;
        }

        return Encoding.UTF8.GetString(data, length);
    }

    /// <summary>
    /// Copies <paramref name="value"/> into an exactly sized native <see cref="DotSwiftBuffer"/> without a length prefix.
    /// Swift adopts the returned buffer as <c>Data</c> without copying it again, and frees it through
    /// the generated <c>*_free_buffer</c> export when that <c>Data</c> is released.
    /// </summary>
    /// <param name="value">The bytes to return to Swift.</param>
    /// <returns>An owned buffer, or a zero-length default buffer when <paramref name="value"/> is empty.</returns>
    /// <exception cref="NullReferenceException">
    /// Thrown when <paramref name="value"/> is <see langword="null"/>.
    /// </exception>
    public static DotSwiftBuffer AllocBytesBuffer(byte[] value)
    {
        if (value is null)
        {
            throw new NullReferenceException("Cannot marshal null for a non-nullable byte array.");
        }

        return AllocBytesBuffer((ReadOnlyMemory<byte>)value);
    }

    /// <inheritdoc cref="AllocBytesBuffer(byte[])"/>
    public static DotSwiftBuffer AllocBytesBuffer(ReadOnlyMemory<byte> value)
    {
        if (value.IsEmpty)
        {
            return default;
        }

        byte* buffer = (byte*)NativeMemory.Alloc((nuint)value.Length);
        value.Span.CopyTo(new Span<byte>(buffer, value.Length));
        return new DotSwiftBuffer(buffer, value.Length);
    }

    /// <summary>
    /// Copies raw bytes borrowed from Swift into a managed array.
    /// </summary>
    /// <param name="data">Pointer to the bytes, or <see langword="null"/> when empty.</param>
    /// <param name="length">The number of bytes to copy.</param>
    /// <returns>The copied bytes, or an empty array when <paramref name="length"/> is zero or negative.</returns>
    public static byte[] ReadBytes(byte* data, int length)
        => length <= 0 || data is null ? [] : new ReadOnlySpan<byte>(data, length).ToArray();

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
