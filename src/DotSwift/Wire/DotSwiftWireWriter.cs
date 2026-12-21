using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using DotSwift.Runtime;

namespace DotSwift.Wire;

/// <summary>
/// High-performance, NativeAOT-safe little-endian binary writer backed directly by native memory.
/// Produces a zero-copy <see cref="DotSwiftBuffer"/> for returning DTOs, collections, and async results to Swift.
/// </summary>
/// <remarks>
/// The writer owns every object handle allocated by <see cref="WriteObjectHandle"/> until ownership moves to Swift
/// via <see cref="DetachBuffer"/> or <see cref="TransferObjectHandles"/>. <see cref="Dispose"/> releases any handles
/// still owned, so a payload that is never delivered does not leak them.
/// </remarks>
public unsafe ref struct DotSwiftWireWriter
{
    private const int DefaultInitialCapacity = 256;

    private byte* _buffer;
    private int _capacity;
    private int _position;

    // The first handle is stored inline so payloads carrying a single object need no managed allocation.
    private nint _firstHandle;
    private List<nint>? _moreHandles;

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
    /// Gets a pointer to the bytes written so far. Invalidated by any further write, <see cref="DetachBuffer"/>,
    /// or <see cref="Dispose"/>.
    /// </summary>
    public readonly byte* WrittenData => _buffer;

    /// <summary>
    /// Gets the number of bytes written so far.
    /// </summary>
    public readonly int WrittenLength => _position;

    /// <summary>Gets the number of bytes currently allocated for the native buffer.</summary>
    internal readonly int Capacity => _capacity;

    /// <summary>
    /// Ensures the native buffer has enough remaining capacity to accommodate <paramref name="additionalBytes"/>,
    /// growing the allocation via <see cref="NativeMemory.Realloc"/> if needed.
    /// </summary>
    /// <param name="additionalBytes">The number of additional bytes required.</param>
    /// <exception cref="InvalidOperationException">Thrown when the payload would exceed 2 GB.</exception>
    private void EnsureCapacity(long additionalBytes)
    {
        long requiredCapacity = _position + additionalBytes;
        if (requiredCapacity <= _capacity) return;

        if (requiredCapacity > int.MaxValue)
        {
            throw new InvalidOperationException("DotSwift wire payload exceeds the maximum size of 2 GB.");
        }

        // Double for amortized small writes. A single large write instead gets its size plus a little headroom,
        // so the fields that follow it do not move the whole payload again.
        long newCapacity = Math.Max(_capacity * 2L, requiredCapacity + requiredCapacity / 8);
        newCapacity = Math.Clamp(newCapacity, DefaultInitialCapacity, int.MaxValue);

        _buffer = (byte*)NativeMemory.Realloc(_buffer, (nuint)newCapacity);
        _capacity = (int)newCapacity;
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
    /// Writes the 32-bit element count that starts a collection and reserves room for its elements up front,
    /// so serializing a large collection does not repeatedly grow and move the buffer.
    /// </summary>
    /// <param name="count">The number of elements that follow.</param>
    /// <param name="minElementSize">The smallest number of bytes any single element can occupy on the wire.</param>
    public void WriteCollectionHeader(int count, int minElementSize)
    {
        EnsureCapacity(sizeof(int) + (long)count * minElementSize);
        WriteInt32(count);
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
    /// Allocates an object handle for <paramref name="instance"/> and writes it as a 64-bit integer.
    /// This writer owns the handle until its payload is handed to Swift.
    /// </summary>
    /// <param name="instance">The non-null .NET object to expose to Swift.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="instance"/> is <see langword="null"/>.
    /// </exception>
    public void WriteObjectHandle(object instance)
    {
        // Grow all storage first so nothing can throw between allocating the handle and tracking it.
        var destination = Reserve(8);
        if (_firstHandle != 0)
        {
            _moreHandles ??= [];
            _moreHandles.EnsureCapacity(_moreHandles.Count + 1);
        }

        nint handle = DotSwiftObjectHandle.Alloc(instance);
        if (_firstHandle == 0)
        {
            _firstHandle = handle;
        }
        else
        {
            _moreHandles!.Add(handle);
        }

        BinaryPrimitives.WriteInt64LittleEndian(destination, handle);
    }

    /// <summary>
    /// Gives up ownership of all object handles written so far without detaching the buffer.
    /// Call this once Swift has received the payload and become responsible for releasing them.
    /// </summary>
    public void TransferObjectHandles()
    {
        _firstHandle = 0;
        _moreHandles = null;
    }

    /// <summary>
    /// Detaches ownership of the underlying native buffer, and of any object handles written into it,
    /// for returning across the C ABI and resets this writer so subsequent calls to <see cref="Dispose"/>
    /// will not free the buffer or release the handles.
    /// The caller becomes responsible for releasing the returned buffer via <see cref="DotSwiftBuffer.Free"/>.
    /// </summary>
    /// <returns>A <see cref="DotSwiftBuffer"/> containing the pointer and written byte length.</returns>
    public DotSwiftBuffer DetachBuffer()
    {
        var result = new DotSwiftBuffer(_buffer, _position);
        _buffer = null;
        _capacity = 0;
        _position = 0;
        TransferObjectHandles();
        return result;
    }

    /// <summary>
    /// Frees the underlying native memory buffer and releases any object handles
    /// whose ownership has not been transferred to Swift.
    /// Safe to call multiple times.
    /// </summary>
    public void Dispose()
    {
        ReleaseObjectHandles();

        if (_buffer is null) return;
        NativeMemory.Free(_buffer);
        _buffer = null;
        _capacity = 0;
        _position = 0;
    }

    private void ReleaseObjectHandles()
    {
        nint firstHandle = _firstHandle;
        var moreHandles = _moreHandles;
        TransferObjectHandles();

        DotSwiftObjectHandle.Release(firstHandle);
        if (moreHandles is null) return;
        foreach (nint handle in moreHandles)
        {
            DotSwiftObjectHandle.Release(handle);
        }
    }
}
