using System.Net.Sockets;
using System.Runtime.InteropServices;
using Backdash.EOS.Native;

namespace Backdash.EOS.Tests;

public sealed class EosEndPointTests
{
    const string Puid = "0002aeeb5b2d4388a3752dd6d31222ec";

    [Theory]
    [InlineData(Puid)]
    [InlineData("A")]
    [InlineData("0002AEEB5B2D4388A3752DD6D31222EC")]
    public void ShouldParseProductUserIds(string value)
    {
        EosEndPoint.TryParse(value, out var endPoint).Should().BeTrue();
        endPoint!.ProductUserId.Should().Be(value.ToLowerInvariant());
        EosEndPoint.Parse(value).Should().Be(endPoint);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("xyz")]
    [InlineData("0002aeeb5b2d4388a3752dd6d31222ec0")]
    [InlineData("0002aeeb-5b2d-4388")]
    public void ShouldRejectInvalidProductUserIds(string? value)
    {
        EosEndPoint.TryParse(value, out _).Should().BeFalse();
        FluentActions.Invoking(() => new EosEndPoint(value!)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ParseShouldThrowFormatException() =>
        FluentActions.Invoking(() => EosEndPoint.Parse("nope")).Should().Throw<FormatException>();

    [Fact]
    public void ShouldTrimWhenParsing() =>
        EosEndPoint.Parse($"  {Puid} ").ProductUserId.Should().Be(Puid);

    [Fact]
    public void ShouldSerializeWithTheFixedSize()
    {
        var address = new EosEndPoint("abc").Serialize();

        address.Size.Should().Be(EosEndPoint.SocketAddressSize);
        address.Buffer.Length.Should().Be(EosEndPoint.SocketAddressSize);
        address.Family.Should().Be(AddressFamily.Unspecified);
    }

    [Fact]
    public void ShouldRoundTripTheSocketAddress()
    {
        EosEndPoint endPoint = new(Puid);
        endPoint.Create(endPoint.Serialize()).Should().Be(endPoint);
    }

    [Fact]
    public void SerializedAddressesShouldBeEqualForTheSameUser()
    {
        new EosEndPoint(Puid).Serialize().Should().Be(new EosEndPoint(Puid.ToUpperInvariant()).Serialize());
        new EosEndPoint(Puid).Serialize().Should().NotBe(new EosEndPoint("abc").Serialize());
    }

    [Fact]
    public void ShouldRejectOtherSocketAddresses() =>
        FluentActions.Invoking(() => new EosEndPoint(Puid).Create(new System.Net.IPEndPoint(0, 1).Serialize()))
            .Should().Throw<ArgumentException>();

    [Fact]
    public void ShouldCompareByProductUserId()
    {
        EosEndPoint a = new(Puid);
        EosEndPoint b = new(Puid.ToUpperInvariant());

        (a == b).Should().BeTrue();
        (a != new EosEndPoint("abc")).Should().BeTrue();
        a.GetHashCode().Should().Be(b.GetHashCode());
        a.ToString().Should().Be($"puid:{Puid}");
    }

    [Fact]
    public unsafe void NativeLayoutsShouldMatchTheEosHeaders()
    {
        sizeof(EosSocketId).Should().Be(40);

        sizeof(EosSendPacketOptions).Should().Be(64);
        Offset<EosSendPacketOptions>(nameof(EosSendPacketOptions.LocalUserId)).Should().Be(8);
        Offset<EosSendPacketOptions>(nameof(EosSendPacketOptions.SocketId)).Should().Be(24);
        Offset<EosSendPacketOptions>(nameof(EosSendPacketOptions.Channel)).Should().Be(32);
        Offset<EosSendPacketOptions>(nameof(EosSendPacketOptions.DataLengthBytes)).Should().Be(36);
        Offset<EosSendPacketOptions>(nameof(EosSendPacketOptions.Data)).Should().Be(40);
        Offset<EosSendPacketOptions>(nameof(EosSendPacketOptions.AllowDelayedDelivery)).Should().Be(48);
        Offset<EosSendPacketOptions>(nameof(EosSendPacketOptions.Reliability)).Should().Be(52);
        Offset<EosSendPacketOptions>(nameof(EosSendPacketOptions.DisableAutoAcceptConnection)).Should().Be(56);

        sizeof(EosReceivePacketOptions).Should().Be(32);
        Offset<EosReceivePacketOptions>(nameof(EosReceivePacketOptions.MaxDataSizeBytes)).Should().Be(16);
        Offset<EosReceivePacketOptions>(nameof(EosReceivePacketOptions.RequestedChannel)).Should().Be(24);

        sizeof(EosGetNextReceivedPacketSizeOptions).Should().Be(24);
        sizeof(EosAcceptConnectionOptions).Should().Be(32);
        sizeof(EosCloseConnectionsOptions).Should().Be(24);
        sizeof(EosAddNotifyPeerConnectionRequestOptions).Should().Be(24);
        sizeof(EosIncomingConnectionRequestInfo).Should().Be(32);
    }

    [Fact]
    public void SocketIdShouldCompareNames()
    {
        var socketId = EosSocketId.Create("Backdash");

        socketId.ApiVersion.Should().Be(EosSocketId.ApiLatest);
        socketId.NameEquals(EosSocketId.Create("Backdash")).Should().BeTrue();
        socketId.NameEquals(EosSocketId.Create("Backdas")).Should().BeFalse();
        socketId.NameEquals(EosSocketId.Create("Backdash2")).Should().BeFalse();
    }

    static int Offset<T>(string field) => (int)Marshal.OffsetOf<T>(field);
}
