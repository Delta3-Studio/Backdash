using System.Net;
using System.Net.Sockets;
using Backdash.Steamworks.Native;

namespace Backdash.Steamworks.Tests;

public sealed class SteamSocketTests : IDisposable
{
    const int Channel = 1;
    const int BufferSize = 64;
    const ulong Peer = 76561198000000001;
    static readonly TimeSpan timeout = TimeSpan.FromSeconds(5);

    readonly FakeSteamMessages steam = new();
    readonly SteamSocket socket;

    public SteamSocketTests() => socket = new(Channel, steam, TimeSpan.FromSeconds(30));

    public void Dispose() => socket.Dispose();

    static SocketAddress NewReceiveAddress() => new(AddressFamily.Unspecified, SteamEndPoint.SocketAddressSize);

    static SocketAddress PeerAddress => new SteamEndPoint(Peer).Serialize();

    [Fact]
    public async Task ReceiveCopiesThePayloadAndTheSender()
    {
        steam.Enqueue(Peer, [1, 2, 3]);
        var buffer = new byte[BufferSize];
        var address = NewReceiveAddress();

        var size = await socket.ReceiveFromAsync(buffer, address, CancellationToken.None);

        buffer[..size].Should().Equal(1, 2, 3);
        address.Should().Be(PeerAddress);
        steam.Released.Should().Be(steam.Allocated);
    }

    [Fact]
    public async Task ReceiveDropsOversizedMessages()
    {
        steam.Enqueue(Peer, new byte[BufferSize + 1]);
        steam.Enqueue(Peer, [42]);
        var buffer = new byte[BufferSize];

        var size = await socket.ReceiveFromAsync(buffer, NewReceiveAddress(), CancellationToken.None);

        buffer[..size].Should().Equal(42);
        socket.DroppedReceivedMessages.Should().Be(1);
        steam.Released.Should().Be(2);
    }

    [Fact]
    public async Task ReceiveDropsMessagesFromNonSteamUsers()
    {
        SteamNetworkingIdentity ipIdentity = new() { Type = 1, Size = 18 };
        steam.Enqueue(ipIdentity, [1]);
        steam.Enqueue(Peer, [2]);
        var buffer = new byte[BufferSize];
        var address = NewReceiveAddress();

        var size = await socket.ReceiveFromAsync(buffer, address, CancellationToken.None);

        buffer[..size].Should().Equal(2);
        address.Should().Be(PeerAddress);
        socket.DroppedReceivedMessages.Should().Be(1);
        steam.Released.Should().Be(2);
    }

    [Fact]
    public async Task ReceiveIgnoresOtherChannels()
    {
        steam.Enqueue(Peer, [1], channel: Channel + 1);
        using CancellationTokenSource cts = new(TimeSpan.FromMilliseconds(100));

        var receive = () => socket.ReceiveFromAsync(new byte[BufferSize], NewReceiveAddress(), cts.Token).AsTask();

        await receive.Should().ThrowAsync<OperationCanceledException>();
        steam.Allocated.Should().Be(0);
    }

    [Fact]
    public async Task UpdateWakesAPendingReceive()
    {
        var receive = socket.ReceiveFromAsync(new byte[BufferSize], NewReceiveAddress(), CancellationToken.None)
            .AsTask();
        await Task.Delay(50);
        receive.IsCompleted.Should().BeFalse();

        steam.Enqueue(Peer, [7]);
        socket.Update();

        (await receive.WaitAsync(timeout)).Should().Be(1);
    }

    [Fact]
    public async Task ReceivePollsWithoutUpdate()
    {
        using SteamSocket polling = new(Channel, steam, TimeSpan.FromMilliseconds(1));
        var receive = polling.ReceiveFromAsync(new byte[BufferSize], NewReceiveAddress(), CancellationToken.None)
            .AsTask();

        steam.Enqueue(Peer, [7]);

        (await receive.WaitAsync(timeout)).Should().Be(1);
    }

    [Fact]
    public async Task ReceiveStopsOnCancellation()
    {
        using CancellationTokenSource cts = new();
        var receive = socket.ReceiveFromAsync(new byte[BufferSize], NewReceiveAddress(), cts.Token).AsTask();

        await cts.CancelAsync();

        await FluentActions.Awaiting(() => receive.WaitAsync(timeout))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task ReceiveAsyncReturnsTheSenderEndPoint()
    {
        steam.Enqueue(Peer, [1, 2]);

        var result = await socket.ReceiveAsync(new byte[BufferSize], CancellationToken.None);

        result.ReceivedBytes.Should().Be(2);
        result.RemoteEndPoint.Should().Be(new SteamEndPoint(Peer));
    }

    [Fact]
    public async Task SendUsesTheSocketChannelAndUnreliableNoNagle()
    {
        var sent = await socket.SendToAsync(new byte[] { 1, 2, 3 }, PeerAddress, CancellationToken.None);

        sent.Should().Be(3);
        var (steamId, data, flags, channel) = steam.Sent.Should().ContainSingle().Subject;
        steamId.Should().Be(Peer);
        data.Should().Equal(1, 2, 3);
        flags.Should().Be(SteamSendFlags.UnreliableNoNagle | SteamSendFlags.AutoRestartBrokenSession);
        channel.Should().Be(Channel);
    }

    [Theory]
    [InlineData(SteamResult.NoConnection)]
    [InlineData(SteamResult.ConnectFailed)]
    [InlineData(SteamResult.LimitExceeded)]
    [InlineData(SteamResult.RateLimitExceeded)]
    [InlineData(SteamResult.Timeout)]
    [InlineData(SteamResult.Busy)]
    [InlineData(SteamResult.Ignored)]
    public async Task TransientSendErrorsDropThePacket(SteamResult result)
    {
        steam.SendResult = result;

        var sent = await socket.SendToAsync(new byte[] { 1, 2 }, PeerAddress, CancellationToken.None);

        sent.Should().Be(2);
        socket.DroppedSentMessages.Should().Be(1);
    }

    [Fact]
    public async Task OtherSendErrorsFail()
    {
        steam.SendResult = SteamResult.InvalidParam;

        var error = await FluentActions
            .Awaiting(() => socket.SendToAsync(new byte[] { 1 }, PeerAddress, CancellationToken.None).AsTask())
            .Should().ThrowAsync<SteamworksException>();

        error.Which.Result.Should().Be(SteamResult.InvalidParam);
    }

    [Fact]
    public async Task SendAfterCloseFails()
    {
        socket.Close();

        await FluentActions
            .Awaiting(() => socket.SendToAsync(new byte[] { 1 }, PeerAddress, CancellationToken.None).AsTask())
            .Should().ThrowAsync<ObjectDisposedException>();

        steam.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task SendToSteamEndPoint()
    {
        await socket.SendToAsync(new byte[] { 1 }, new SteamEndPoint(Peer), CancellationToken.None);

        steam.Sent.Should().ContainSingle().Which.SteamId.Should().Be(Peer);
    }

    [Fact]
    public void SendToOtherEndPointsFails() =>
        FluentActions.Invoking(() =>
                socket.SendToAsync(new byte[] { 1 }, new IPEndPoint(IPAddress.Loopback, 9000), CancellationToken.None))
            .Should().Throw<ArgumentException>();

    [Fact]
    public async Task SendToInvalidAddressFails() =>
        await FluentActions
            .Awaiting(() => socket.SendToAsync(new byte[] { 1 },
                new SocketAddress(AddressFamily.Unspecified, SteamEndPoint.SocketAddressSize),
                CancellationToken.None).AsTask())
            .Should().ThrowAsync<ArgumentException>();

    [Fact]
    public void RejectsInvalidPollInterval() =>
        FluentActions.Invoking(() => new SteamSocket(Channel, steam, TimeSpan.Zero))
            .Should().Throw<ArgumentOutOfRangeException>();
}
