using System.Net;
using System.Net.Sockets;
using Backdash.Network.Client;

namespace Backdash.Tests.Specs.Unit.Network;

public sealed class MessagePeerSocketTests
{
    static readonly TimeSpan timeout = TimeSpan.FromSeconds(5);
    static readonly SocketAddress peer = new IPEndPoint(IPAddress.Loopback, 9001).Serialize();
    static readonly SocketAddress other = new IPEndPoint(IPAddress.Loopback, 9002).Serialize();

    readonly List<(SocketAddress To, byte[] Data)> sent = [];

    MessagePeerSocket CreateSocket(MessagePeerSocketOptions? options = null) =>
        new(9000, (to, data) => sent.Add((to, data.ToArray())), options);

    // like the session does: the receive address has the size of the peer addresses
    static SocketAddress NewReceiveAddress() =>
        new(AddressFamily.InterNetwork, SocketAddress.GetMaximumAddressSize(AddressFamily.InterNetwork));

    [Fact]
    public async Task ReceivesPushedMessagesWithTheSender()
    {
        using var socket = CreateSocket();
        socket.TryPush(peer, [1, 2, 3]).Should().BeTrue();
        var buffer = new byte[16];
        var address = NewReceiveAddress();

        var size = await socket.ReceiveFromAsync(buffer, address, CancellationToken.None);

        buffer[..size].Should().Equal(1, 2, 3);
        address.Should().Be(peer, "Backdash matches the peers comparing socket addresses");
    }

    [Fact]
    public async Task ReceiveFailsWhenTheAddressSizeIsWrong()
    {
        using var socket = CreateSocket();
        socket.TryPush(peer, [1]);
        SocketAddress tooBig = new(AddressFamily.InterNetwork, 128);

        // a bigger address would never be equal to the peer address: fail loudly instead
        await FluentActions
            .Awaiting(() => socket.ReceiveFromAsync(new byte[16], tooBig, CancellationToken.None).AsTask())
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*ReceiveSocketAddressSize*16*");
    }

    [Fact]
    public async Task SentAddressesKeepTheirSize()
    {
        using var socket = CreateSocket(new() { SendMode = MessageSendMode.Queued });
        var ipv6 = new IPEndPoint(IPAddress.IPv6Loopback, 9001).Serialize();

        await socket.SendToAsync(new byte[] { 1 }, ipv6, CancellationToken.None);
        await socket.SendToAsync(new byte[] { 2 }, peer, CancellationToken.None);
        socket.FlushSends();

        // the transport can look the recipients up by address
        sent.Select(x => x.To).Should().Equal(ipv6, peer);
    }

    [Fact]
    public async Task PendingReceiveIsWokenByPush()
    {
        using var socket = CreateSocket();
        var receive = socket.ReceiveFromAsync(new byte[16], NewReceiveAddress(), CancellationToken.None).AsTask();
        await Task.Delay(20);
        receive.IsCompleted.Should().BeFalse();

        socket.TryPush(peer, [7]);

        (await receive.WaitAsync(timeout)).Should().Be(1);
    }

    [Fact]
    public async Task DropsMessagesWhenTheReceiveQueueIsFull()
    {
        using var socket = CreateSocket(new() { ReceiveQueueCapacity = 1 });

        socket.TryPush(peer, [1]).Should().BeTrue();
        socket.TryPush(peer, [2]).Should().BeFalse();

        socket.DroppedReceivedMessages.Should().Be(1);
        var buffer = new byte[16];
        await socket.ReceiveFromAsync(buffer, NewReceiveAddress(), CancellationToken.None);
        buffer[0].Should().Be(1);
    }

    [Fact]
    public async Task DropsMessagesBiggerThanTheReceiveBuffer()
    {
        using var socket = CreateSocket();
        socket.TryPush(peer, new byte[32]);
        socket.TryPush(peer, [42]);
        var buffer = new byte[16];

        var size = await socket.ReceiveFromAsync(buffer, NewReceiveAddress(), CancellationToken.None);

        buffer[..size].Should().Equal(42);
        socket.DroppedReceivedMessages.Should().Be(1);
    }

    [Fact]
    public async Task ReceiveStopsOnCancellation()
    {
        using var socket = CreateSocket();
        using CancellationTokenSource cts = new();
        var receive = socket.ReceiveFromAsync(new byte[16], NewReceiveAddress(), cts.Token).AsTask();

        await cts.CancelAsync();

        await FluentActions.Awaiting(() => receive.WaitAsync(timeout))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task CloseStopsPendingReceives()
    {
        var socket = CreateSocket();
        var receive = socket.ReceiveFromAsync(new byte[16], NewReceiveAddress(), CancellationToken.None).AsTask();

        socket.Close();

        await FluentActions.Awaiting(() => receive.WaitAsync(timeout)).Should().ThrowAsync<ObjectDisposedException>();
        socket.TryPush(peer, [1]).Should().BeFalse();
    }

    [Fact]
    public async Task ImmediateModeSendsRightAway()
    {
        using var socket = CreateSocket();

        var size = await socket.SendToAsync(new byte[] { 1, 2 }, peer, CancellationToken.None);

        size.Should().Be(2);
        sent.Should().ContainSingle().Which.Data.Should().Equal(1, 2);
        sent[0].To.Should().Be(peer);
    }

    [Fact]
    public async Task ImmediateModeReportsSenderErrors()
    {
        using MessagePeerSocket socket = new(9000, (_, _) => throw new InvalidOperationException("boom"));

        await FluentActions
            .Awaiting(() => socket.SendToAsync(new byte[] { 1 }, peer, CancellationToken.None).AsTask())
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task QueuedModeSendsOnlyOnFlush()
    {
        using var socket = CreateSocket(new() { SendMode = MessageSendMode.Queued });
        var buffer = new byte[] { 1, 2 };

        await socket.SendToAsync(buffer, peer, CancellationToken.None);
        await socket.SendToAsync(new byte[] { 3 }, new IPEndPoint(IPAddress.Loopback, 9002), CancellationToken.None);
        buffer[0] = 99; // the session reuses its send buffer: the message must be a copy

        sent.Should().BeEmpty();
        socket.PendingSends.Should().Be(2);

        socket.FlushSends().Should().Be(2);

        sent.Select(x => x.Data).Should().BeEquivalentTo([new byte[] { 1, 2 }, [3]], o => o.WithStrictOrdering());
        sent.Select(x => x.To).Should().Equal(peer, other);
        socket.FlushSends().Should().Be(0);
    }

    [Fact]
    public async Task QueuedModeDropsWhenTheSendQueueIsFull()
    {
        using var socket = CreateSocket(new() { SendMode = MessageSendMode.Queued, SendQueueCapacity = 1 });

        await socket.SendToAsync(new byte[] { 1 }, peer, CancellationToken.None);
        var size = await socket.SendToAsync(new byte[] { 2 }, peer, CancellationToken.None);

        size.Should().Be(1, "a dropped message is like a lost datagram");
        socket.DroppedSentMessages.Should().Be(1);
        socket.FlushSends().Should().Be(1);
    }

    [Fact]
    public async Task SendAfterCloseFails()
    {
        var socket = CreateSocket();
        socket.Close();

        await FluentActions
            .Awaiting(() => socket.SendToAsync(new byte[] { 1 }, peer, CancellationToken.None).AsTask())
            .Should().ThrowAsync<ObjectDisposedException>();
    }

    [Fact]
    public async Task ReceiveAsyncUsesTheEndPointFactory()
    {
        IPEndPoint template = new(IPAddress.Any, 0);
        using var socket = CreateSocket(new() { EndPointFactory = address => template.Create(address) });
        socket.TryPush(peer, [1]);

        var result = await socket.ReceiveAsync(new byte[16], CancellationToken.None);

        result.RemoteEndPoint.Should().Be(new IPEndPoint(IPAddress.Loopback, 9001));
    }

    [Fact]
    public async Task ReceiveAsyncRequiresTheEndPointFactory()
    {
        using var socket = CreateSocket();

        await FluentActions.Awaiting(() => socket.ReceiveAsync(new byte[16], CancellationToken.None).AsTask())
            .Should().ThrowAsync<NotSupportedException>();
    }
}
