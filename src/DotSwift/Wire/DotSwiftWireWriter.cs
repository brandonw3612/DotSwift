using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace DotSwift.Wire;

/// <summary>
/// High-performance, NativeAOT-safe little-endian binary writer backed directly by native memory.
/// Produces a zero-copy <see cref="DotSwiftBuffer"/> for returning DTOs, collections, and async results to Swift.
/// </summary>
public unsafe ref struct DotSwiftWireWriter
{
    private const int DefaultInitialCapacity = 256;

    private byte* _buffer;
    private int _capacity;
    private int _position;

    /// <summary>
    /// Initializes a new instance of the <see cref="DotSwiftWireWriter"/> struct
    /// with the specified initial capacity on the unmanaged heap.
    /// </summary>
    /// <param name="initialCapacity">
    /// The initial capacity of the native buffer in bytes.
    /// When less than or equal to zero, defaults to <c>256</c> bytes.
    /// </param>
    public DotSwiftWireWriter(int initialCapacity = DefaultInitialCapacity)
    {
        _capacity = initialCapacity > 0 ? initialCapacity : DefaultInitialCapacity;
        _buffer = (byte*)NativeMemory.Alloc((nuint)_capacity);
        _position = 0;
    }

    /// <summary>
    /// Ensures the native buffer has enough remaining capacity to accommodate <paramref name="additionalBytes"/>,
    /// growing the allocation exponentially via <see cref="NativeMemory.Realloc"/> if needed.
    /// </summary>
    /// <param name="additionalBytes">The number of additional bytes required.</param>
    private void EnsureCapacity(int additionalBytes)
    {
        int requiredCapacity = _position + additionalBytes;
        if (requiredCapacity <= _capacity) return;

        int newCapacity = _capacity == 0 ? DefaultInitialCapacity : _capacity;
        while (newCapacity < requiredCapacity) newCapacity *= 2;

        _buffer = (byte*)NativeMemory.Realloc(_buffer, (nuint)newCapacity);
        _capacity = newCapacity;
    }

    /// <summary>
    /// Reserves a contiguous slice of <paramref name="byteCount"/> bytes in the native buffer
    /// and advances the write position.
    /// </summary>
    /// <param name="byteCount">The number of bytes to reserve.</param>
    /// <returns>A <see cref="Span{T}"/> pointing to the reserved region.</returns>
    private Span<byte> Reserve(int byteCount)
    {
        EnsureCapacity(byteCount);
        var destination = new Span<byte>(_buffer + _position, byteCount);
        _position += byteCount;
        return destination;
    }

    /// <summary>
    /// Writes a <see cref="bool"/> value as a single byte
    /// (<c>0</c> for <see langword="false"/>, <c>1</c> for <see langword="true"/>).
    /// </summary>
    /// <param name="value">The <see cref="bool"/> value to write.</param>
    public void WriteBool(bool value) => Reserve(1)[0] = value ? (byte)1 : (byte)0;

    /// <summary>
    /// Writes a signed 8-bit integer (<see cref="sbyte"/>) as a single byte.
    /// </summary>
    /// <param name="value">The <see cref="sbyte"/> value to write.</param>
    public void WriteInt8(sbyte value) => Reserve(1)[0] = unchecked((byte)value);

    /// <summary>
    /// Writes an unsigned 8-bit integer (<see cref="byte"/>) as a single byte.
    /// </summary>
    /// <param name="value">The <see cref="byte"/> value to write.</param>
    public void WriteUInt8(byte value) => Reserve(1)[0] = value;

    /// <summary>
    /// Writes a signed 16-bit integer (<see cref="short"/>) in little-endian byte order.
    /// </summary>
    /// <param name="value">The <see cref="short"/> value to write.</param>
    public void WriteInt16(short value) => BinaryPrimitives.WriteInt16LittleEndian(
        Reserve(2), value
    );

    /// <summary>
    /// Writes an unsigned 16-bit integer (<see cref="ushort"/>) in little-endian byte order.
    /// </summary>
    /// <param name="value">The <see cref="ushort"/> value to write.</param>
    public void WriteUInt16(ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(
        Reserve(2), value
    );

    /// <summary>
    /// Writes a signed 32-bit integer (<see cref="int"/>) in little-endian byte order.
    /// </summary>
    /// <param name="value">The <see cref="int"/> value to write.</param>
    public void WriteInt32(int value) => BinaryPrimitives.WriteInt32LittleEndian(
        Reserve(4), value
    );

    /// <summary>
    /// Writes an unsigned 32-bit integer (<see cref="uint"/>) in little-endian byte order.
    /// </summary>
    /// <param name="value">The <see cref="uint"/> value to write.</param>
    public void WriteUInt32(uint value) => BinaryPrimitives.WriteUInt32LittleEndian(
        Reserve(4), value
    );

    /// <summary>
    /// Writes a signed 64-bit integer (<see cref="long"/>) in little-endian byte order.
    /// </summary>
    /// <param name="value">The <see cref="long"/> value to write.</param>
    public void WriteInt64(long value) => BinaryPrimitives.WriteInt64LittleEndian(
        Reserve(8), value
    );

    /// <summary>
    /// Writes an unsigned 64-bit integer (<see cref="ulong"/>) in little-endian byte order.
    /// </summary>
    /// <param name="value">The <see cref="ulong"/> value to write.</param>
    public void WriteUInt64(ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(
        Reserve(8), value
    );

    /// <summary>
    /// Writes an IEEE 754 single-precision floating-point number (<see cref="float"/>) in little-endian byte order.
    /// </summary>
    /// <param name="value">The <see cref="float"/> value to write.</param>
    public void WriteFloat(float value) => BinaryPrimitives.WriteInt32LittleEndian(
        Reserve(4), BitConverter.SingleToInt32Bits(value)
    );

    /// <summary>
    /// Writes an IEEE 754 double-precision floating-point number (<see cref="double"/>) in little-endian byte order.
    /// </summary>
    /// <param name="value">The <see cref="double"/> value to write.</param>
    public void WriteDouble(double value) => BinaryPrimitives.WriteInt64LittleEndian(
        Reserve(8), BitConverter.DoubleToInt64Bits(value)
    );

    /// <summary>
    /// Writes a non-nullable UTF-8 encoded <see cref="string"/> prefixed by its 32-bit little-endian byte length.
    /// </summary>
    /// <param name="value">The non-null string to write.</param>
    /// <exception cref="NullReferenceException">
    /// Thrown when <paramref name="value"/> is <see langword="null"/>.
    /// </exception>
    public void WriteString(string value)
    {
        if (value is null)
        {
            throw new NullReferenceException("Cannot serialize null for a non-nullable string.");
        }

        if (value.Length == 0)
        {
            WriteInt32(0);
            return;
        }

        int byteCount = Encoding.UTF8.GetByteCount(value);
        WriteInt32(byteCount);
        Encoding.UTF8.GetBytes(value.AsSpan(), Reserve(byteCount));
    }

    /// <summary>
    /// Writes a raw byte sequence prefixed by its 32-bit little-endian length.
    /// </summary>
    /// <param name="bytes">The bytes to write.</param>
    public void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        WriteInt32(bytes.Length);
        if (bytes.Length > 0)
        {
            bytes.CopyTo(Reserve(bytes.Length));
        }
    }

    /// <summary>
    /// Writes a <see cref="Guid"/> as 16 RFC 4122 big-endian bytes (matches Swift <c>UUID</c>).
    /// </summary>
    /// <param name="value">The <see cref="Guid"/> to write.</param>
    public void WriteGuid(Guid value) => value.TryWriteBytes(Reserve(16), bigEndian: true, out _);

    /// <summary>
    /// Writes a <see cref="DateTime"/> as UTC ticks (100ns intervals)
    /// relative to the Unix epoch (1970-01-01T00:00:00Z).
    /// Values with <see cref="DateTimeKind.Unspecified"/> are treated as UTC.
    /// </summary>
    /// <param name="value">The <see cref="DateTime"/> to write.</param>
    public void WriteDateTime(DateTime value)
    {
        long utcTicks = value.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc).Ticks
            : value.ToUniversalTime().Ticks;
        WriteInt64(utcTicks - DateTime.UnixEpoch.Ticks);
    }

    /// <summary>
    /// Writes a <see cref="DateTimeOffset"/> as UTC ticks relative to the Unix epoch.
    /// </summary>
    /// <param name="value">The <see cref="DateTimeOffset"/> to write.</param>
    public void WriteDateTimeOffset(DateTimeOffset value) => WriteInt64(value.UtcTicks - DateTime.UnixEpoch.Ticks);

    /// <summary>
    /// Writes a <see cref="TimeSpan"/> as total seconds (<see cref="double"/>, matches Swift <c>TimeInterval</c>).
    /// </summary>
    /// <param name="value">The <see cref="TimeSpan"/> to write.</param>
    public void WriteTimeSpan(TimeSpan value) => WriteDouble(value.TotalSeconds);

    /// <summary>
    /// Writes a <see cref="decimal"/> as an invariant-culture UTF-8 decimal string for lossless base-10 precision.
    /// </summary>
    /// <param name="value">The <see cref="decimal"/> to write.</param>
    public void WriteDecimal(decimal value) => WriteString(value.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// Writes a non-nullable <see cref="Uri"/> as its UTF-8 string representation,
    /// using <see cref="Uri.AbsoluteUri"/> (RFC 3986 percent-encoded) for absolute URIs
    /// and <see cref="Uri.OriginalString"/> for relative URIs.
    /// </summary>
    /// <param name="value">The <see cref="Uri"/> to write.</param>
    /// <exception cref="NullReferenceException">
    /// Thrown when <paramref name="value"/> is <see langword="null"/>.
    /// </exception>
    public void WriteUri(Uri value)
    {
        if (value is null)
        {
            throw new NullReferenceException("Cannot serialize null for a non-nullable Uri.");
        }

        WriteString(value.IsAbsoluteUri ? value.AbsoluteUri : value.OriginalString);
    }

    /// <summary>
    /// Detaches ownership of the underlying native buffer for returning across the C ABI
    /// and resets this writer so subsequent calls to <see cref="Dispose"/> will not free the buffer.
    /// The caller becomes responsible for releasing the returned buffer via <see cref="DotSwiftBuffer.Free"/>.
    /// </summary>
    /// <returns>A <see cref="DotSwiftBuffer"/> containing the pointer and written byte length.</returns>
    public DotSwiftBuffer DetachBuffer()
    {
        var result = new DotSwiftBuffer(_buffer, _position);
        _buffer = null;
        _capacity = 0;
        _position = 0;
        return result;
    }

    /// <summary>
    /// Frees the underlying native memory buffer if ownership has not been transferred via <see cref="DetachBuffer"/>.
    /// Safe to call multiple times.
    /// </summary>
    public void Dispose()
    {
        if (_buffer is null) return;
        NativeMemory.Free(_buffer);
        _buffer = null;
        _capacity = 0;
        _position = 0;
    }
}
