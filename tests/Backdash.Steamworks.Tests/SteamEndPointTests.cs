using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Backdash.Steamworks.Native;

namespace Backdash.Steamworks.Tests;

public class SteamEndPointTests
{
    const ulong SteamId = 76561198000000001;

    [Theory]
    [InlineData("76561198000000001")]
    [InlineData("steamid:76561198000000001")]
    [InlineData("STEAMID:76561198000000001")]
    [InlineData(" 76561198000000001 ")]
    public void ParsesSteamIds(string value) =>
        SteamEndPoint.Parse(value).SteamId.Should().Be(SteamId);

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("steamid:")]
    [InlineData("ip:127.0.0.1")]
    [InlineData("18446744073709551616")]
    public void RejectsInvalidSteamIds(string value)
    {
        SteamEndPoint.TryParse(value, out _).Should().BeFalse();
        FluentActions.Invoking(() => SteamEndPoint.Parse(value)).Should().Throw<FormatException>();
    }

    [Fact]
    public void RejectsZero() =>
        FluentActions.Invoking(() => new SteamEndPoint(0)).Should().Throw<ArgumentOutOfRangeException>();

    [Fact]
    public void EqualityUsesTheSteamId()
    {
        SteamEndPoint endPoint = new(SteamId);

        endPoint.Should().Be(new SteamEndPoint(SteamId));
        endPoint.GetHashCode().Should().Be(new SteamEndPoint(SteamId).GetHashCode());
        endPoint.Should().NotBe(new SteamEndPoint(SteamId + 1));
        (endPoint == new SteamEndPoint(SteamId)).Should().BeTrue();
        (endPoint != new SteamEndPoint(SteamId + 1)).Should().BeTrue();
    }

    [Fact]
    public void SerializeRoundTrips()
    {
        SteamEndPoint endPoint = new(SteamId);

        var address = endPoint.Serialize();

        address.Size.Should().Be(SteamEndPoint.SocketAddressSize);
        address.Family.Should().Be(AddressFamily.Unspecified);
        endPoint.Create(address).Should().Be(endPoint);
    }

    [Fact]
    public void SerializedAddressesAreEqualForTheSameSteamId()
    {
        // Backdash matches the received messages comparing socket addresses
        new SteamEndPoint(SteamId).Serialize().Should().Be(new SteamEndPoint(SteamId).Serialize());
        new SteamEndPoint(SteamId).Serialize().Should().NotBe(new SteamEndPoint(SteamId + 1).Serialize());
    }

    [Fact]
    public void ReceivedAddressMatchesTheSerializedEndPoint()
    {
        SocketAddress received = new(AddressFamily.Unspecified, SteamEndPoint.SocketAddressSize);
        received.Buffer.Span[2..].Fill(0xAB);

        SteamEndPoint.Write(received, SteamId);

        received.Should().Be(new SteamEndPoint(SteamId).Serialize());
    }

    [Fact]
    public void CreateRejectsInvalidAddresses()
    {
        SteamEndPoint endPoint = new(SteamId);

        FluentActions.Invoking(() => endPoint.Create(new(AddressFamily.Unspecified, SteamEndPoint.SocketAddressSize)))
            .Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => endPoint.Create(new(AddressFamily.Unspecified, 8)))
            .Should().Throw<ArgumentException>();
    }

    [Fact]
    public void FormatsAsSteamNetworkingIdentity() =>
        new SteamEndPoint(SteamId).ToString().Should().Be($"steamid:{SteamId}");

    [Fact]
    public void NativeLayoutMatchesTheSteamworksSdk()
    {
        // Offsets from steamnetworkingtypes.h, the same on every 64-bit platform
        Marshal.SizeOf<SteamNetworkingIdentity>().Should().Be(136);
        Marshal.OffsetOf<SteamNetworkingIdentity>(nameof(SteamNetworkingIdentity.SteamId64)).Should().Be(8);
        Marshal.OffsetOf<SteamNetworkingMessage>(nameof(SteamNetworkingMessage.Data)).Should().Be(0);
        Marshal.OffsetOf<SteamNetworkingMessage>(nameof(SteamNetworkingMessage.Size)).Should().Be(8);
        Marshal.OffsetOf<SteamNetworkingMessage>(nameof(SteamNetworkingMessage.IdentityPeer)).Should().Be(16);
        Marshal.OffsetOf<SteamNetworkingMessage>(nameof(SteamNetworkingMessage.Channel)).Should().Be(192);
    }
}
