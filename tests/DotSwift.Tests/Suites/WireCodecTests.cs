using DotSwift.Wire;

namespace DotSwift.Tests.Suites;

public sealed class WireCodecTests
{
    [Fact]
    public void PrimitivesAndBuiltInTypes_RoundTrip()
    {
        var guid = Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00");
        var dateTime = new DateTime(2025, 6, 15, 10, 20, 30, 500, DateTimeKind.Utc);
        var dateTimeOffset = new DateTimeOffset(2026, 12, 1, 3, 15, 0, TimeSpan.Zero);
        var timeSpan = TimeSpan.FromSeconds(1234.5);
        decimal decimalValue = 98765432109876543210.123456m;
        var uri = new Uri("https://dotswift.dev/docs?lang=swift");
        byte[] payload = Enumerable.Range(0, 512).Select(i => (byte)(i % 251)).ToArray();

        DotSwiftBuffer buffer;
        var writer = new DotSwiftWireWriter(initialCapacity: 16); // force Realloc multiple times
        try
        {
            writer.WriteBool(true);
            writer.WriteBool(false);
            writer.WriteInt8(-42);
            writer.WriteUInt8(200);
            writer.WriteInt16(-12345);
            writer.WriteUInt16(54321);
            writer.WriteInt32(int.MinValue);
            writer.WriteUInt32(uint.MaxValue);
            writer.WriteInt64(long.MinValue);
            writer.WriteUInt64(ulong.MaxValue);
            writer.WriteFloat(3.5f);
            writer.WriteDouble(-123.456789);
            writer.WriteString("Hello 🌍 DotSwift 中文");
            writer.WriteString(string.Empty);
            writer.WriteBytes(payload);
            writer.WriteGuid(guid);
            writer.WriteDateTime(dateTime);
            writer.WriteDateTimeOffset(dateTimeOffset);
            writer.WriteTimeSpan(timeSpan);
            writer.WriteDecimal(decimalValue);
            writer.WriteUri(uri);
            buffer = writer.DetachBuffer();
        }
        catch
        {
            writer.Dispose();
            throw;
        }

        unsafe
        {
            try
            {
                var reader = new DotSwiftWireReader(buffer.Data, buffer.Length);
                Assert.True(reader.ReadBool());
                Assert.False(reader.ReadBool());
                Assert.Equal((sbyte)-42, reader.ReadInt8());
                Assert.Equal((byte)200, reader.ReadUInt8());
                Assert.Equal((short)-12345, reader.ReadInt16());
                Assert.Equal((ushort)54321, reader.ReadUInt16());
                Assert.Equal(int.MinValue, reader.ReadInt32());
                Assert.Equal(uint.MaxValue, reader.ReadUInt32());
                Assert.Equal(long.MinValue, reader.ReadInt64());
                Assert.Equal(ulong.MaxValue, reader.ReadUInt64());
                Assert.Equal(3.5f, reader.ReadFloat());
                Assert.Equal(-123.456789, reader.ReadDouble(), precision: 12);
                Assert.Equal("Hello 🌍 DotSwift 中文", reader.ReadString());
                Assert.Equal(string.Empty, reader.ReadString());
                Assert.Equal(payload, reader.ReadBytes());
                Assert.Equal(guid, reader.ReadGuid());
                Assert.Equal(dateTime, reader.ReadDateTime());
                Assert.Equal(dateTimeOffset, reader.ReadDateTimeOffset());
                Assert.Equal(timeSpan, reader.ReadTimeSpan());
                Assert.Equal(decimalValue, reader.ReadDecimal());
                Assert.Equal(uri, reader.ReadUri());
            }
            finally
            {
                DotSwiftBuffer.Free(buffer);
            }
        }
    }
}
