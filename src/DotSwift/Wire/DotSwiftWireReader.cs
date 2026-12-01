using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace DotSwift.Wire;

/// <summary>
/// High-performance, zero-copy little-endian binary reader for decoding DTOs and collections from Swift.
/// </summary>
public unsafe ref struct DotSwiftWireReader
{
    private readonly ReadOnlySpan<byte> _buffer;
    private int _position;

    /// <summary>
    /// Initializes a new instance of the <see cref="DotSwiftWireReader"/> struct
    /// backed by a native memory pointer and byte length.
    /// </summary>
    /// <param name="data">Pointer to the encoded wire payload, or <see langword="null"/> for an empty buffer.</param>
    /// <param name="length">Length of the encoded wire payload in bytes.</param>
    public DotSwiftWireReader(byte* data, int length)
    {
        _buffer = data is not null && length > 0
            ? new ReadOnlySpan<byte>(data, length)
            : ReadOnlySpan<byte>.Empty;
        _position = 0;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DotSwiftWireReader"/> struct
    /// backed by a <see cref="ReadOnlySpan{T}"/> buffer.
    /// </summary>
    /// <param name="buffer">The encoded wire buffer to read from.</param>
    public DotSwiftWireReader(ReadOnlySpan<byte> buffer)
    {
        _buffer = buffer;
        _position = 0;
    }

    /// <summary>
    /// Reads a slice of <paramref name="byteCount"/> bytes from the buffer and advances the read position.
    /// </summary>
    /// <param name="byteCount">The number of bytes to read.</param>
    /// <returns>A <see cref="ReadOnlySpan{T}"/> covering the requested slice of bytes.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when <paramref name="byteCount"/> is negative or exceeds the remaining bytes in the buffer.
    /// </exception>
    private ReadOnlySpan<byte> ReadSlice(int byteCount)
    {
        if (byteCount < 0 || _position + byteCount > _buffer.Length)
        {
            throw new InvalidOperationException(
                $"DotSwiftWireReader out of bounds: " +
                $"requested {byteCount} bytes at offset {_position} of {_buffer.Length}."
            );
        }

        var slice = _buffer.Slice(_position, byteCount);
        _position += byteCount;
        return slice;
    }

    /// <summary>
    /// Reads a <see cref="bool"/> value encoded as a single byte (non-zero is <see langword="true"/>).
    /// </summary>
    /// <returns>The decoded <see cref="bool"/> value.</returns>
    public bool ReadBool() => ReadSlice(1)[0] != 0;

    /// <summary>
    /// Reads a signed 8-bit integer (<see cref="sbyte"/>) from the buffer.
    /// </summary>
    /// <returns>The decoded <see cref="sbyte"/> value.</returns>
    public sbyte ReadInt8() => unchecked((sbyte)ReadSlice(1)[0]);

    /// <summary>
    /// Reads an unsigned 8-bit integer (<see cref="byte"/>) from the buffer.
    /// </summary>
    /// <returns>The decoded <see cref="byte"/> value.</returns>
    public byte ReadUInt8() => ReadSlice(1)[0];

    /// <summary>
    /// Reads a signed 16-bit integer (<see cref="short"/>) in little-endian byte order.
    /// </summary>
    /// <returns>The decoded <see cref="short"/> value.</returns>
    public short ReadInt16() => BinaryPrimitives.ReadInt16LittleEndian(ReadSlice(2));

    /// <summary>
    /// Reads an unsigned 16-bit integer (<see cref="ushort"/>) in little-endian byte order.
    /// </summary>
    /// <returns>The decoded <see cref="ushort"/> value.</returns>
    public ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(ReadSlice(2));

    /// <summary>
    /// Reads a signed 32-bit integer (<see cref="int"/>) in little-endian byte order.
    /// </summary>
    /// <returns>The decoded <see cref="int"/> value.</returns>
    public int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(ReadSlice(4));

    /// <summary>
    /// Reads an unsigned 32-bit integer (<see cref="uint"/>) in little-endian byte order.
    /// </summary>
    /// <returns>The decoded <see cref="uint"/> value.</returns>
    public uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(ReadSlice(4));

    /// <summary>
    /// Reads a signed 64-bit integer (<see cref="long"/>) in little-endian byte order.
    /// </summary>
    /// <returns>The decoded <see cref="long"/> value.</returns>
    public long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(ReadSlice(8));

    /// <summary>
    /// Reads an unsigned 64-bit integer (<see cref="ulong"/>) in little-endian byte order.
    /// </summary>
    /// <returns>The decoded <see cref="ulong"/> value.</returns>
    public ulong ReadUInt64() => BinaryPrimitives.ReadUInt64LittleEndian(ReadSlice(8));

    /// <summary>
    /// Reads an IEEE 754 single-precision floating-point number (<see cref="float"/>) in little-endian byte order.
    /// </summary>
    /// <returns>The decoded <see cref="float"/> value.</returns>
    public float ReadFloat() => BitConverter.Int32BitsToSingle(
        BinaryPrimitives.ReadInt32LittleEndian(ReadSlice(4))
    );

    /// <summary>
    /// Reads an IEEE 754 double-precision floating-point number (<see cref="double"/>) in little-endian byte order.
    /// </summary>
    /// <returns>The decoded <see cref="double"/> value.</returns>
    public double ReadDouble() => BitConverter.Int64BitsToDouble(
        BinaryPrimitives.ReadInt64LittleEndian(ReadSlice(8))
    );

    /// <summary>
    /// Reads a UTF-8 <see cref="string"/> prefixed by its 32-bit little-endian byte length.
    /// </summary>
    /// <returns>
    /// The decoded <see cref="string"/>, or <see cref="string.Empty"/> when the encoded length is zero.
    /// </returns>
    public string ReadString()
    {
        int length = ReadInt32();
        return length == 0 ? string.Empty : Encoding.UTF8.GetString(ReadSlice(length));
    }

    /// <summary>
    /// Reads a byte array prefixed by its 32-bit little-endian length.
    /// </summary>
    /// <returns>The decoded byte array, or an empty array when the encoded length is zero.</returns>
    public byte[] ReadBytes()
    {
        int length = ReadInt32();
        return length == 0 ? [] : ReadSlice(length).ToArray();
    }

    /// <summary>
    /// Reads a <see cref="Guid"/> encoded as 16 RFC 4122 big-endian bytes (matching Swift <c>UUID</c>).
    /// </summary>
    /// <returns>The decoded <see cref="Guid"/> value.</returns>
    public Guid ReadGuid() => new(ReadSlice(16), bigEndian: true);

    /// <summary>
    /// Reads a UTC <see cref="DateTime"/> encoded as 64-bit ticks (100ns intervals)
    /// relative to the Unix epoch (1970-01-01T00:00:00Z).
    /// </summary>
    /// <returns>The decoded UTC <see cref="DateTime"/> value.</returns>
    public DateTime ReadDateTime() => new(DateTime.UnixEpoch.Ticks + ReadInt64(), DateTimeKind.Utc);

    /// <summary>
    /// Reads a <see cref="DateTimeOffset"/> encoded as 64-bit UTC ticks relative to the Unix epoch with a zero offset.
    /// </summary>
    /// <returns>The decoded <see cref="DateTimeOffset"/> value.</returns>
    public DateTimeOffset ReadDateTimeOffset() => new(DateTime.UnixEpoch.Ticks + ReadInt64(), TimeSpan.Zero);

    /// <summary>
    /// Reads a <see cref="TimeSpan"/> encoded as total seconds
    /// (<see cref="double"/>, matching Swift <c>TimeInterval</c>).
    /// </summary>
    /// <returns>The decoded <see cref="TimeSpan"/> value.</returns>
    public TimeSpan ReadTimeSpan() => TimeSpan.FromSeconds(ReadDouble());

    /// <summary>
    /// Reads a <see cref="decimal"/> encoded as an invariant-culture UTF-8 string for lossless base-10 precision.
    /// </summary>
    /// <returns>The decoded <see cref="decimal"/> value.</returns>
    public decimal ReadDecimal() => decimal.Parse(ReadString(), CultureInfo.InvariantCulture);

    /// <summary>
    /// Reads a <see cref="Uri"/> encoded as its UTF-8 string representation.
    /// </summary>
    /// <returns>The decoded <see cref="Uri"/> value.</returns>
    public Uri ReadUri() => new(ReadString(), UriKind.RelativeOrAbsolute);
}
