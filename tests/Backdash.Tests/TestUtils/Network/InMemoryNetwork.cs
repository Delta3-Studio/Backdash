using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Backdash.Network.Client;

namespace Backdash.Tests.TestUtils.Network;

/// <summary>
///     In-memory UDP-like network for running real sessions without sockets.
///     Supports fixed latency, random packet loss and duplication (seeded, so failures are reproducible).
/// </summary>
public sealed class InMemoryNetwork(int seed = 42)
{
    readonly ConcurrentDictionary<int, InMemorySocket> sockets = new();
    readonly Random random = new(seed);
    readonly Lock randomLock = new();
    long sentPackets;
    long droppedPackets;

    public TimeSpan Latency { get; set; } = TimeSpan.Zero;
    public double PacketLoss { get; set; }
    public double PacketDuplication { get; set; }

    public long SentPackets => Interlocked.Read(ref sentPackets);
    public long DroppedPackets => Interlocked.Read(ref droppedPackets);

    public InMemorySocket Create(int port)
    {
        InMemorySocket socket = new(this, port);
        if (!sockets.TryAdd(port, socket))
            throw new InvalidOperationException($"port {port} already in use");
        return socket;
    }

    double NextRandom()
    {
        lock (randomLock) return random.NextDouble();
    }

    internal void Deliver(int fromPort, int toPort, ReadOnlySpan<byte> data)
    {
        Interlocked.Increment(ref sentPackets);
        if (!sockets.TryGetValue(toPort, out var target))
            return;

        if (PacketLoss > 0 && NextRandom() < PacketLoss)
        {
            Interlocked.Increment(ref droppedPackets);
            return;
        }

        var deliverAt = Stopwatch.GetTimestamp() + (long)(Latency.TotalSeconds * Stopwatch.Frequency);
        Datagram datagram = new(data.ToArray(), fromPort, deliverAt);
        target.Enqueue(datagram);

        if (PacketDuplication > 0 && NextRandom() < PacketDuplication)
            target.Enqueue(datagram);
    }

    internal void Remove(int port) => sockets.TryRemove(port, out _);

    internal readonly record struct Datagram(byte[] Data, int FromPort, long DeliverAt);
}

public sealed class InMemorySocket : IPeerSocket
{
    readonly InMemoryNetwork network;

    readonly Channel<InMemoryNetwork.Datagram> inbox = Channel.CreateUnbounded<InMemoryNetwork.Datagram>(new()
    {
        SingleReader = true,
        SingleWriter = false,
    });

    internal InMemorySocket(InMemoryNetwork network, int port)
    {
        this.network = network;
        Port = port;
    }

    public AddressFamily AddressFamily => AddressFamily.InterNetwork;
    public int Port { get; }

    internal void Enqueue(InMemoryNetwork.Datagram datagram) => inbox.Writer.TryWrite(datagram);

    public async ValueTask<int> ReceiveFromAsync(
        Memory<byte> buffer, SocketAddress address, CancellationToken cancellationToken)
    {
        var datagram = await inbox.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);

        var remaining = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), datagram.DeliverAt);
        if (remaining > TimeSpan.Zero)
            await Task.Delay(remaining, cancellationToken).ConfigureAwait(false);

        var from = new IPEndPoint(IPAddress.Loopback, datagram.FromPort).Serialize();
        address.Size = from.Size;
        from.Buffer.CopyTo(address.Buffer);

        datagram.Data.CopyTo(buffer);
        return datagram.Data.Length;
    }

    public async ValueTask<SocketReceiveFromResult> ReceiveAsync(Memory<byte> buffer,
        CancellationToken cancellationToken)
    {
        SocketAddress address = new(AddressFamily);
        var size = await ReceiveFromAsync(buffer, address, cancellationToken).ConfigureAwait(false);
        return new()
        {
            ReceivedBytes = size,
            RemoteEndPoint = new IPEndPoint(IPAddress.Any, 0).Create(address),
        };
    }

    public ValueTask<int> SendToAsync(
        ReadOnlyMemory<byte> buffer, SocketAddress socketAddress, CancellationToken cancellationToken)
    {
        var endpoint = (IPEndPoint)new IPEndPoint(IPAddress.Any, 0).Create(socketAddress);
        network.Deliver(Port, endpoint.Port, buffer.Span);
        return ValueTask.FromResult(buffer.Length);
    }

    public ValueTask<int> SendToAsync(
        ReadOnlyMemory<byte> buffer, EndPoint remoteEndPoint, CancellationToken cancellationToken)
    {
        network.Deliver(Port, ((IPEndPoint)remoteEndPoint).Port, buffer.Span);
        return ValueTask.FromResult(buffer.Length);
    }

    public void Close()
    {
        inbox.Writer.TryComplete();
        network.Remove(Port);
    }

    public void Dispose() => Close();
}
