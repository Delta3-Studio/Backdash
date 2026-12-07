using System.Buffers;
using System.Text;
using Backdash.Network;
using Backdash.Serialization;

namespace Backdash.Tests.Specs.Unit.Serialization;

public class Utf8StringSerializationTests
{
    [Theory]
    [InlineData("ascii only")]
    [InlineData("ação çé")]
    [InlineData("日本語テキスト")]
    [InlineData("emoji 😀 pair")]
    public void ShouldReadNonAsciiSpanAndAdvanceByBytes(string value)
    {
        ArrayBufferWriter<byte> buffer = new();
        BinaryBufferWriter writer = new(buffer, Endianness.LittleEndian);
        writer.WriteUtf8String(value);
        writer.Write(42);

        var offset = 0;
        BinaryBufferReader reader = new(buffer.WrittenSpan, ref offset, Endianness.LittleEndian);

        // destination has unrelated content, which must not affect the read
        Span<char> read = new string('x', value.Length).ToCharArray();
        reader.ReadUtf8String(in read);

        read.ToString().Should().Be(value);
        offset.Should().Be(System.Text.Encoding.UTF8.GetByteCount(value));
        reader.ReadInt32().Should().Be(42);
    }

    [Theory]
    [InlineData("ação çé")]
    [InlineData("emoji 😀 pair")]
    public void ShouldReadNonAsciiListOverExistingContent(string value)
    {
        ArrayBufferWriter<byte> buffer = new();
        BinaryBufferWriter writer = new(buffer, Endianness.LittleEndian);
        writer.WriteUtf8String(value.ToList());
        writer.Write(42);

        var offset = 0;
        BinaryBufferReader reader = new(buffer.WrittenSpan, ref offset, Endianness.LittleEndian);

        List<char> read = "previous content".ToList();
        reader.ReadUtf8String(in read);

        new string(read.ToArray()).Should().Be(value);
        reader.ReadInt32().Should().Be(42);
    }

    [Fact]
    public void ShouldReadStringBuilderAndAdvanceByBytes()
    {
        ArrayBufferWriter<byte> buffer = new();
        BinaryBufferWriter writer = new(buffer, Endianness.LittleEndian);
        writer.Write(new StringBuilder("hello"));
        writer.Write(42);

        var offset = 0;
        BinaryBufferReader reader = new(buffer.WrittenSpan, ref offset, Endianness.LittleEndian);

        StringBuilder read = new();
        reader.Read(read);

        read.ToString().Should().Be("hello");
        reader.ReadInt32().Should().Be(42);
    }
}
