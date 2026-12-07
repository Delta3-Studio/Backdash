using System.Buffers.Binary;
using Backdash.Core;
using Backdash.Network;
using Backdash.Network.Messages;
using Backdash.Serialization;

namespace Backdash.Tests.Specs.Unit.Network;

public class MalformedMessageTests
{
    // StartFrame(4) + AckFrame(4) + DisconnectRequested(1) + PeerCount(1)
    const int PeerCountOffset = 9;

    static byte[] CreateInputMessageBytes(byte peerCount, ushort numBits, int extraBytes = 2048)
    {
        // ConnectStatus = Disconnected(1) + LastFrame(4)
        var size = PeerCountOffset + 1 + (peerCount * 5) + 1 + 2 + extraBytes;
        var bytes = new byte[size];
        bytes[PeerCountOffset] = peerCount;
        var numBitsOffset = PeerCountOffset + 1 + (peerCount * 5) + 1;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(numBitsOffset), numBits);
        return bytes;
    }

    static void DeserializeInput(byte[] bytes)
    {
        var offset = 0;
        BinaryBufferReader reader = new(bytes, ref offset, Endianness.LittleEndian);
        InputMessage msg = new();
        msg.Deserialize(reader);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(64)]
    [InlineData(255)]
    public void ShouldRejectPeerCountAboveMaxPlayers(byte peerCount)
    {
        var bytes = CreateInputMessageBytes(peerCount, 0);
        var action = () => DeserializeInput(bytes);
        action.Should().Throw<NetcodeDeserializationException>();
    }

    [Fact]
    public void ShouldAcceptMaxPeerCount()
    {
        var bytes = CreateInputMessageBytes(Max.NumberOfPlayers, 8);
        var action = () => DeserializeInput(bytes);
        action.Should().NotThrow();
    }

    [Theory]
    [InlineData((Max.CompressedBytes * 8) + 1)]
    [InlineData(ushort.MaxValue)]
    public void ShouldRejectNumBitsAboveBuffer(int numBits)
    {
        var bytes = CreateInputMessageBytes(2, (ushort)numBits, extraBytes: 9000);
        var action = () => DeserializeInput(bytes);
        action.Should().Throw<NetcodeDeserializationException>();
    }

    [Fact]
    public void ShouldRejectNumBitsAboveReceivedData()
    {
        var bytes = CreateInputMessageBytes(2, 64, extraBytes: 4);
        var action = () => DeserializeInput(bytes);
        action.Should().Throw<NetcodeDeserializationException>();
    }

    [Theory]
    [InlineData(11)]
    [InlineData(50)]
    [InlineData(ushort.MaxValue)]
    public void ShouldMapUnknownMessageTypeToUnknown(ushort type)
    {
        var bytes = new byte[Header.Size];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, type);
        var offset = 0;
        BinaryBufferReader reader = new(bytes, ref offset, Endianness.LittleEndian);
        Header header = new();
        header.Deserialize(reader);
        header.Type.Should().Be(MessageType.Unknown);
    }
}
