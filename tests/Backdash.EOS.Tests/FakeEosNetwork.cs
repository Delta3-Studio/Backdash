using System.Net;
using Backdash.EOS.Native;

namespace Backdash.EOS.Tests;

/// <summary>
///     In-memory EOS P2P: delivers the packets between the fake APIs, filtering by channel like EOS.
/// </summary>
sealed class FakeEosNetwork
{
    readonly Dictionary<SocketAddress, FakeEosP2PApi> peers = [];

    public FakeEosP2PApi Create(string productUserId, string socketName, byte channel)
    {
        FakeEosP2PApi api = new(this, new EosEndPoint(productUserId).Serialize(), socketName, channel);
        peers[api.Address] = api;
        return api;
    }

    public FakeEosP2PApi Peer(string productUserId) => peers[new EosEndPoint(productUserId).Serialize()];

    public bool Deliver(SocketAddress from, SocketAddress to, string socketName, byte channel, ReadOnlySpan<byte> data)
    {
        if (!peers.TryGetValue(to, out var target) || target.Disposed)
            return false;

        if (target.Channel == channel)
            target.Inbox.Enqueue(new(from, socketName, data.ToArray()));

        return true;
    }
}

sealed record FakePacket(SocketAddress From, string SocketName, byte[] Data);

sealed class FakeEosP2PApi(FakeEosNetwork network, SocketAddress address, string socketName, byte channel)
    : IEosP2PApi
{
    public SocketAddress Address { get; } = address;
    public string SocketName { get; } = socketName;
    public byte Channel { get; } = channel;

    public Queue<FakePacket> Inbox { get; } = new();
    public List<SocketAddress> Accepted { get; } = [];
    public HashSet<int> CallingThreads { get; } = [];
    public Action<SocketAddress>? ConnectionRequestHandler { get; private set; }
    public int SentPackets { get; private set; }
    public int CloseConnectionsCalls { get; private set; }
    public bool Disposed { get; private set; }

    /// <summary>When set, returned by <see cref="SendPacket" /> instead of sending.</summary>
    public EosResult? SendResult { get; set; }

    public EosResult SendPacket(SocketAddress to, ReadOnlySpan<byte> data)
    {
        Track();
        if (SendResult is { } result)
            return result;

        if (data.Length > EosP2PTransport.MaxPacketSize)
            return EosResult.InvalidParameters;

        if (!network.Deliver(Address, to, SocketName, Channel, data))
            return EosResult.NoConnection;

        SentPackets++;
        return EosResult.Success;
    }

    public EosResult ReceivePacket(Span<byte> buffer, out SocketAddress? from, out int size)
    {
        Track();
        from = null;
        size = 0;

        if (!Inbox.TryDequeue(out var packet))
            return EosResult.NotFound;

        packet.Data.CopyTo(buffer);
        size = packet.Data.Length;

        if (packet.SocketName == SocketName)
            from = packet.From;

        return EosResult.Success;
    }

    public EosResult AcceptConnection(SocketAddress remote)
    {
        Track();
        Accepted.Add(remote);
        return EosResult.Success;
    }

    public EosResult CloseConnections()
    {
        Track();
        CloseConnectionsCalls++;
        return EosResult.Success;
    }

    public void SetConnectionRequestHandler(Action<SocketAddress>? handler)
    {
        Track();
        ConnectionRequestHandler = handler;
    }

    /// <summary>Simulates an incoming connection request, as EOS does while the platform ticks.</summary>
    public void RequestConnection(SocketAddress remote) => ConnectionRequestHandler?.Invoke(remote);

    public void Dispose()
    {
        Track();
        Disposed = true;
    }

    void Track()
    {
        lock (CallingThreads)
            CallingThreads.Add(Environment.CurrentManagedThreadId);
    }
}
