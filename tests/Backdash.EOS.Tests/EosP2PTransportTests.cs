using System.Net;
using Backdash.Network.Client;
using Backdash.Options;

namespace Backdash.EOS.Tests;

public sealed class EosP2PTransportTests : IDisposable
{
    const byte Channel = 1;
    const string Local = "aaaa";
    const string Peer = "bbbb";
    const string Stranger = "cccc";

    readonly FakeEosNetwork network = new();
    readonly INetcodeSession session = A.Fake<INetcodeSession>();
    readonly FakeEosP2PApi peer;
    readonly EosP2PTransport transport;

    public EosP2PTransportTests()
    {
        peer = network.Create(Peer, "Backdash", Channel);
        transport = NewTransport(Local);
    }

    public void Dispose()
    {
        transport.Dispose();
        session.Dispose();
    }

    EosP2PTransport NewTransport(string puid, EosP2POptions? options = null) =>
        new(options ?? new(), opts => channel => network.Create(puid, opts.SocketName, channel));

    FakeEosP2PApi LocalApi => network.Peer(Local);

    static SocketAddress Address(string puid) => new EosEndPoint(puid).Serialize();

    void AddEndpoint(string puid)
    {
        EosEndPoint endPoint = new(puid);
        transport.OnEndpointAdded(session, endPoint, NetcodePlayer.CreateRemote(endPoint));
    }

    void CloseEndpoint(string puid)
    {
        EosEndPoint endPoint = new(puid);
        transport.OnEndpointClosed(session, endPoint, NetcodePlayer.CreateRemote(endPoint));
    }

    MessagePeerSocket CreateSocket() => (MessagePeerSocket)transport.Create(Channel, new NetcodeOptions());

    [Theory]
    [InlineData(-1)]
    [InlineData(256)]
    [InlineData(9000)]
    public void ShouldRejectPortsThatAreNotChannels(int port) =>
        FluentActions.Invoking(() => transport.Create(port, new NetcodeOptions()))
            .Should().Throw<ArgumentOutOfRangeException>();

    [Fact]
    public void ShouldCreateTheSocketOnTheChannel()
    {
        var socket = CreateSocket();

        socket.Port.Should().Be(Channel);
        transport.Channel.Should().Be(Channel);
        LocalApi.Channel.Should().Be(Channel);
        LocalApi.SocketName.Should().Be("Backdash");
    }

    [Fact]
    public void ShouldBeUsedByOneSession()
    {
        CreateSocket();
        FluentActions.Invoking(CreateSocket).Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("with space")]
    [InlineData("a23456789012345678901234567890123")]
    public void ShouldValidateTheSocketName(string socketName) =>
        FluentActions.Invoking(() => NewTransport(Local, new() { SocketName = socketName }))
            .Should().Throw<InvalidOperationException>();

    [Fact]
    public void PublicConstructorShouldValidateTheArguments()
    {
        FluentActions.Invoking(() => new EosP2PTransport(0, Local)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => new EosP2PTransport(1, "nope")).Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task PumpShouldSendTheQueuedPackets()
    {
        var socket = CreateSocket();

        await socket.SendToAsync(new byte[] { 1, 2, 3 }, Address(Peer), CancellationToken.None);
        peer.Inbox.Should().BeEmpty("the packets are only sent by the pump");

        transport.Pump();

        peer.Inbox.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new FakePacket(Address(Local), "Backdash", [1, 2, 3]));
    }

    [Fact]
    public async Task PumpShouldReceiveThePackets()
    {
        var socket = CreateSocket();
        peer.SendPacket(Address(Local), [4, 5]).Should().Be(EosResult.Success);

        transport.Pump().Should().Be(1);

        var buffer = new byte[EosP2PTransport.MaxPacketSize];
        var from = new SocketAddress(System.Net.Sockets.AddressFamily.Unspecified, EosEndPoint.SocketAddressSize);
        var size = await socket.ReceiveFromAsync(buffer, from, CancellationToken.None);

        size.Should().Be(2);
        buffer[..size].Should().Equal(4, 5);
        from.Should().Be(Address(Peer));
    }

    [Fact]
    public async Task SessionPumpShouldExchangeThePackets()
    {
        var socket = CreateSocket();
        await socket.SendToAsync(new byte[] { 1 }, Address(Peer), CancellationToken.None);
        peer.SendPacket(Address(Local), [2]);

        INetcodePlugin plugin = transport;
        plugin.OnPump(session);

        peer.Inbox.Should().ContainSingle();
        LocalApi.Inbox.Should().BeEmpty();
    }

    [Fact]
    public void PumpShouldReadAtMostMaxPacketsPerPump()
    {
        using var limited = NewTransport("dddd", new() { MaxPacketsPerPump = 2 });
        limited.Create(Channel, new NetcodeOptions());
        for (var i = 0; i < 3; i++)
            peer.SendPacket(Address("dddd"), [(byte)i]);

        limited.Pump().Should().Be(2);
        limited.Pump().Should().Be(1);
    }

    [Fact]
    public void ShouldDropThePacketsOfOtherSockets()
    {
        CreateSocket();
        var other = network.Create(Stranger, "Lobby", Channel);
        other.SendPacket(Address(Local), [1]);

        transport.Pump().Should().Be(0);
        transport.DroppedReceivedPackets.Should().Be(1);
    }

    [Fact]
    public void ShouldIgnoreThePacketsOfOtherChannels()
    {
        CreateSocket();
        var other = network.Create(Stranger, "Backdash", Channel + 1);
        other.SendPacket(Address(Local), [1]);

        LocalApi.Inbox.Should().BeEmpty();
    }

    [Theory]
    [InlineData(EosResult.NoConnection)]
    [InlineData(EosResult.LimitExceeded)]
    [InlineData(EosResult.TooManyRequests)]
    [InlineData(EosResult.InvalidUser)]
    public async Task ShouldDropThePacketsEosCannotSend(EosResult result)
    {
        var socket = CreateSocket();
        LocalApi.SendResult = result;

        await socket.SendToAsync(new byte[] { 1 }, Address(Peer), CancellationToken.None);
        transport.Pump();

        transport.DroppedSentPackets.Should().Be(1);
    }

    [Fact]
    public async Task ShouldThrowOnSendErrors()
    {
        var socket = CreateSocket();
        LocalApi.SendResult = EosResult.InvalidState;

        await socket.SendToAsync(new byte[] { 1 }, Address(Peer), CancellationToken.None);

        FluentActions.Invoking(transport.Pump).Should().Throw<EosException>()
            .Which.Result.Should().Be(EosResult.InvalidState);
    }

    [Fact]
    public void ShouldAcceptTheConnectionsOfTheEndpoints()
    {
        CreateSocket();
        AddEndpoint(Peer);
        transport.OnSessionStart(session);

        LocalApi.RequestConnection(Address(Stranger));
        LocalApi.RequestConnection(Address(Peer));

        LocalApi.Accepted.Should().Equal(Address(Peer));
    }

    [Fact]
    public void ShouldCountTheEndpoints()
    {
        AddEndpoint(Peer);
        AddEndpoint(Peer);

        CloseEndpoint(Peer);
        transport.IsEndpoint(Address(Peer)).Should().BeTrue();

        CloseEndpoint(Peer);
        transport.IsEndpoint(Address(Peer)).Should().BeFalse();
    }

    [Fact]
    public void ShouldNotAcceptConnectionsWhenDisabled()
    {
        using var manual = NewTransport("dddd", new() { AutoAcceptConnections = false });
        manual.Create(Channel, new NetcodeOptions());
        manual.OnSessionStart(session);

        network.Peer("dddd").ConnectionRequestHandler.Should().BeNull();
    }

    [Fact]
    public void ShouldStopAcceptingWhenTheSessionCloses()
    {
        CreateSocket();
        transport.OnSessionStart(session);
        transport.OnSessionClose(session);

        LocalApi.ConnectionRequestHandler.Should().BeNull();
    }

    [Fact]
    public void ShouldRequireItsSocketToStart() =>
        FluentActions.Invoking(() => transport.OnSessionStart(session)).Should().Throw<InvalidOperationException>();

    [Fact]
    public void ShouldRejectOtherEndpoints() =>
        FluentActions.Invoking(() => transport.OnEndpointAdded(session, new IPEndPoint(IPAddress.Loopback, 1),
                NetcodePlayer.CreateRemote(new IPEndPoint(IPAddress.Loopback, 1))))
            .Should().Throw<ArgumentException>();

    [Fact]
    public async Task DisposeShouldCloseTheConnections()
    {
        var socket = CreateSocket();
        transport.OnSessionStart(session);

        transport.Dispose();
        transport.Dispose();

        LocalApi.CloseConnectionsCalls.Should().Be(1);
        LocalApi.ConnectionRequestHandler.Should().BeNull();
        LocalApi.Disposed.Should().BeTrue();

        await socket.SendToAsync(new byte[] { 1 }, Address(Peer), CancellationToken.None);
        transport.Pump().Should().Be(0);
        peer.Inbox.Should().BeEmpty();
    }
}
