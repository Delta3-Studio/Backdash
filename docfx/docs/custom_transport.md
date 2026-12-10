# Custom Transport

By default, Backdash sends its packets over UDP with [`UdpSocket`](xref:Backdash.Network.Client.UdpSocket). The
transport is an abstraction: implement [`IPeerSocket`](xref:Backdash.Network.Client.IPeerSocket), give the session an
[`IPeerSocketFactory`](xref:Backdash.Network.Client.IPeerSocketFactory) that creates it, and the session runs over
whatever your socket uses: a platform SDK (Steam, consoles), a relay service, an in-process channel for tests, and so on.

Only network sessions use a socket: [remote and spectator sessions](session_modes.md). Local, sync-test, and replay
sessions never create one.

## How the session uses the socket

Each remote or spectator session has **one** socket:

1. During `Build()`, the session calls
   [`IPeerSocketFactory.Create(port, options)`](xref:Backdash.Network.Client.IPeerSocketFactory.Create*) with
   [`NetcodeOptions.LocalPort`](xref:Backdash.Options.NetcodeOptions.LocalPort) and the session's
   [`NetcodeOptions`](xref:Backdash.Options.NetcodeOptions).
   Exceptions thrown by the factory come out of `Build()`.
2. On `Start()`, an internal peer client starts two loops: a **receive loop** that calls `ReceiveFromAsync` over and
   over, and a **send loop** that takes serialized messages from a queue and calls `SendToAsync`.
3. On every `BeginFrame()` (and every [`Pump()`](xref:Backdash.INetcodeSession.Pump*)), the session calls
   [`IPeerSocket.Update()`](xref:Backdash.Network.Client.IPeerSocket.Update*) from your game loop.
4. When the session stops, it calls `Close()` and then `Dispose()` on the socket. These calls can happen more than
   once, so make them idempotent.

### Endpoints and `SocketAddress`

Players are created with a `System.Net.EndPoint` (for example
[`NetcodePlayer.CreateRemote(EndPoint)`](xref:Backdash.NetcodePlayer.CreateRemote*)). The session never sends to the
`EndPoint` directly. It calls `EndPoint.Serialize()` once, and afterwards works with the resulting
`System.Net.SocketAddress`:

- **Sending**: `SendToAsync(buffer, socketAddress, token)` receives the serialized address of the peer.
- **Receiving**: the receive loop allocates one `SocketAddress`. `ReceiveFromAsync` must write the sender's address into
  it. The session then compares it with each peer's serialized address using `SocketAddress.Equals`. Packets that do
  not match any peer are ignored.

> [!WARNING]
> `SocketAddress.Equals` compares the **whole buffer** of the addresses, not only their first `Size` bytes. An address
> allocated with a bigger capacity never equals a smaller serialized endpoint, even after setting its `Size`. So the
> receive address must be allocated with exactly the size of your serialized endpoints (see below).

This allows any addressing scheme. With a custom `EndPoint` subclass:

- override `Serialize()` to put your address bytes in a `SocketAddress`;
- override `AddressFamily` (use `AddressFamily.Unspecified` if it is not an IP address);
- make your socket write **exactly the same bytes and size** into the receive `SocketAddress`;
- set [`ProtocolOptions.ReceiveSocketAddressSize`](xref:Backdash.Options.ProtocolOptions.ReceiveSocketAddressSize) to
  that size. When it is `0` (the default), the receive address is created with
  `SocketAddress.GetMaximumAddressSize(socket.AddressFamily)`, which is right for IP sockets only.

The receive `SocketAddress` is created with your socket's
[`AddressFamily`](xref:Backdash.Network.Client.IPeerSocket.AddressFamily) and that size.

### Buffers

- The receive buffer and the send buffer are each allocated once, with
  [`ProtocolOptions.UdpPacketBufferSize`](xref:Backdash.Options.ProtocolOptions.UdpPacketBufferSize) bytes. The default
  (`0`) becomes `4 × 512 × 2` = 4096 bytes. Your transport must be able to carry packets of that size, or you must set
  the option lower.
- Buffers are reused. Copy the data in `SendToAsync` if your transport keeps it after the returned task completes.
  In `ReceiveFromAsync`, write the payload into the given buffer and return its length.
- Outgoing messages wait in a queue of
  [`ProtocolOptions.MaxPackageQueue`](xref:Backdash.Options.ProtocolOptions.MaxPackageQueue) entries (default `64`).
  When it is full, the oldest message is dropped.
- Simulated latency ([`NetworkLatency`](xref:Backdash.Options.ProtocolOptions.NetworkLatency) /
  [`NetworkFixedLatency`](xref:Backdash.Options.ProtocolOptions.NetworkFixedLatency)) is applied in the send loop,
  before your socket is called, so it works with any transport (see [Network Testing](network_testing.md)).

## The `IPeerSocket` contract

| Member | Used by Backdash | Expected behavior |
|---|---|---|
| `int Port` | Yes | The bound port. Reported by [`INetcodeSessionInfo.LocalPort`](xref:Backdash.INetcodeSessionInfo.LocalPort). |
| `AddressFamily AddressFamily` | Yes | Address family for the receive `SocketAddress`. |
| `ReceiveFromAsync(Memory<byte> buffer, SocketAddress address, CancellationToken)` | Yes | Wait for one datagram, copy it into `buffer`, write the sender into `address`, and return the byte count. Returning `0` means "nothing received": the loop calls it again. |
| `SendToAsync(ReadOnlyMemory<byte> buffer, SocketAddress socketAddress, CancellationToken)` | Yes | Send the whole buffer and return `buffer.Length`. |
| `Close()` | Yes | Stop the transport. Called when the session stops. |
| `Dispose()` | Yes | Release resources. Called after `Close()`. |
| `Update()` | Yes | Optional (empty default implementation). Called from `BeginFrame()` (once per frame) and `Pump()`, on the game loop thread. Use it for transports that must be polled on the main thread. |
| `ReceiveAsync(Memory<byte>, CancellationToken)` | No | Not called by the current session code. `UdpSocket` and `SteamSocket` implement it. |
| `SendToAsync(ReadOnlyMemory<byte>, EndPoint, CancellationToken)` | No | Same as above. |

### Errors and cancellation

The loops handle exceptions as follows:

| Where | Exception | Result |
|---|---|---|
| Receive / send | `OperationCanceledException`, `TaskCanceledException` | The loop stops normally (session shutdown). |
| Receive / send | `SocketException` with a transient error (`ConnectionReset`, `HostUnreachable`, `MessageSize`, `WouldBlock`, ...) | Logged as a warning; the loop continues. |
| Receive | Any other exception | Logged as an error; **the receive loop stops**. |
| Send | Other `SocketException`, or `ObjectDisposedException` | Logged as an error; **the send loop stops**. |
| Send | Any other exception | Logged as an error; that message is dropped and the loop continues. |

So `ReceiveFromAsync` must honor its `CancellationToken`: the session cancels it on shutdown. When the peer is
unreachable, throw a `SocketException` with a transient error code, or return `0`. Do not throw an exception that would
stop the receive loop.

## Registering a socket factory

Use [`WithSocketFactory`](xref:Backdash.NetcodeSessionBuilder%601.WithSocketFactory*) on the builder. It accepts an
instance, a type with a parameterless constructor, or a delegate:

```csharp
using System.Net;
using Backdash;
using Backdash.Network.Client;

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(9000)
    // bind the default UDP socket to a specific network interface
    .WithSocketFactory((port, options) => new UdpSocket(IPAddress.Parse("192.168.0.10"), port))
    .WithPlayers(
        NetcodePlayer.CreateLocal(),
        NetcodePlayer.CreateRemote(IPAddress.Parse("192.168.0.20"), 9000)
    )
    .Build();
```

```csharp
builder.WithSocketFactory(new MySocketFactory());
builder.WithSocketFactory<MySocketFactory>();
```

All of them set [`ServicesConfig<TInput>.PeerSocketFactory`](xref:Backdash.Options.ServicesConfig%601.PeerSocketFactory),
which you can also assign inside [`ConfigureServices`](xref:Backdash.NetcodeSessionBuilder%601.ConfigureServices*).
If no factory is set, the session creates `new UdpSocket(port, options.UseIPv6)`.

The factory receives the session's [`NetcodeOptions`](xref:Backdash.Options.NetcodeOptions), so it can read
transport settings from [`NetcodeOptions.Meta`](xref:Backdash.Options.NetcodeOptions.Meta):

```csharp
builder
    .Configure(options => options.Meta["relay-host"] = "relay.example.com")
    .WithSocketFactory((port, options) =>
    {
        var host = (string)options.Meta["relay-host"];
        return new MyRelaySocket(host, port);
    });
```

> [!NOTE]
> The `port` passed to the factory is [`NetcodeOptions.LocalPort`](xref:Backdash.Options.NetcodeOptions.LocalPort)
> after validation. It must be between `1` and `65535`. If you leave it at `0`, Backdash replaces it with a free
> **UDP** port of the local machine. Transports that use the port for something else (the Steam transport uses it as a
> channel number) should set it explicitly with `WithPort`.

## Threading

[`NetcodeOptions.UseBackgroundThreads`](xref:Backdash.Options.NetcodeOptions.UseBackgroundThreads) (default `true`,
set with [`WithBackgroundThreads`](xref:Backdash.NetcodeSessionBuilder%601.WithBackgroundThreads*)) controls how the
send and receive loops are started:

- `true`: they are started on the thread pool when you call `Start()`.
- `false`: they are started from the thread that calls `Start()`. They are still asynchronous loops: after the first
  `await`, they continue on whatever thread completes your socket's tasks.

In both cases, assume that:

- `ReceiveFromAsync` and `SendToAsync` run **off your game loop thread**, and can run at the same time as each other.
  There is only one receive call and one send call in progress at a time.
- `Update()` runs on the thread that calls `BeginFrame()` or `Pump()`.
- [Plugin](plugins.md) hooks such as `OnFrameBegin`, `OnFrameEnd` and `OnPump` run on the game loop thread too.

If your transport's API is not thread-safe, or must be called from one thread, use a
[`MessagePeerSocket`](#message-based-transports-messagepeersocket) in queued mode: it keeps the packets in thread-safe
queues, and your code exchanges them with the transport on the game loop thread.

## Message based transports: `MessagePeerSocket`

Most platform and relay SDKs send and receive messages instead of exposing a socket.
[`MessagePeerSocket`](xref:Backdash.Network.Client.MessagePeerSocket) adapts any of them, so you don't have to write
the `IPeerSocket` async loops yourself:

- you give it a [`MessageSender`](xref:Backdash.Network.Client.MessageSender) that sends one message to a
  `SocketAddress` through your transport;
- you hand it the messages your transport receives with
  [`TryPush(from, payload)`](xref:Backdash.Network.Client.MessagePeerSocket.TryPush*), which is thread-safe and copies
  the data.

```csharp
using Backdash;
using Backdash.Network.Client;

MessagePeerSocket socket = new(port, (to, data) => transport.Send(MyEndPoint.FromAddress(to), data));
transport.OnMessage += (from, data) => socket.TryPush(from.Serialize(), data);

builder
    .WithSocketFactory((_, _) => socket)
    // the size of MyEndPoint.Serialize(): see "Endpoints and SocketAddress"
    .ConfigureProtocol(protocol => protocol.ReceiveSocketAddressSize = MyEndPoint.SocketAddressSize);
```

The messages are datagrams: they may be lost, but must not be merged or split by the transport. When a receive queue is
full, new messages are dropped and counted
([`DroppedReceivedMessages`](xref:Backdash.Network.Client.MessagePeerSocket.DroppedReceivedMessages)), like lost UDP
datagrams. If the receive address size is wrong, `ReceiveFromAsync` throws an `InvalidOperationException` that tells
the right `ReceiveSocketAddressSize`.

[`MessagePeerSocketOptions.SendMode`](xref:Backdash.Network.Client.MessagePeerSocketOptions.SendMode) chooses where
the sender runs:

| Mode | Sender called | Use it for |
|---|---|---|
| `Immediate` (default) | Right away, from the session send loop (a background thread). | Thread-safe transports. |
| `Queued` | Only by [`FlushSends()`](xref:Backdash.Network.Client.MessagePeerSocket.FlushSends*), on the thread calling it. | Transports that must be called from one thread, e.g. the game thread. |

In queued mode, exchange the messages with the transport from a [plugin](plugins.md), whose frame hooks run on the
game loop thread. Flushing in `OnFrameEnd` sends the inputs of the frame right away:

```csharp
using System.Net;
using Backdash;
using Backdash.Network.Client;
using Backdash.Options;

public sealed class MyTransportPlugin(MessagePeerSocket socket, MyTransport transport) : INetcodePlugin
{
    void Exchange()
    {
        socket.FlushSends();                             // calls the MessageSender
        while (transport.TryReceive(out var from, out var data))
            socket.TryPush(from.Serialize(), data);
    }

    public void OnFrameBegin(INetcodeSession session, bool isSynchronizing) => Exchange();
    public void OnFrameEnd(INetcodeSession session) => Exchange();
    public void OnPump(INetcodeSession session) => Exchange(); // session.Pump(), e.g. while paused

    public void OnSessionStart(INetcodeSession session) { }
    public void OnSessionClose(INetcodeSession session) { }
    public void OnEndpointAdded(INetcodeSession session, EndPoint endpoint, NetcodePlayer player) { }
    public void OnEndpointClosed(INetcodeSession session, EndPoint endpoint, NetcodePlayer player) { }
    public void Dispose() { }
}
```

With a queued socket, the game must keep calling the frame methods, or
[`INetcodeSession.Pump()`](xref:Backdash.INetcodeSession.Pump*) when it doesn't advance frames: nothing is sent or
received in between. [Backdash.EOS](platform_networking.md#epic-online-services-with-backdasheos) works this way.

## Example: in-memory transport

This transport delivers packets between sessions in the same process. It is useful for tests and for running several
peers in one process. Peers use normal loopback `IPEndPoint`s, so you can create players with
[`NetcodePlayer.CreateRemote(port)`](xref:Backdash.NetcodePlayer.CreateRemote*).

```csharp
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using Backdash.Network.Client;
using Backdash.Options;

public sealed class InMemoryNetwork : IPeerSocketFactory
{
    readonly ConcurrentDictionary<int, Channel<(byte[] Data, SocketAddress From)>> inboxes = new();

    public IPeerSocket Create(int port, NetcodeOptions options) => new InMemorySocket(this, port);

    internal Channel<(byte[] Data, SocketAddress From)> Inbox(int port) =>
        inboxes.GetOrAdd(port, _ => Channel.CreateUnbounded<(byte[], SocketAddress)>());

    internal void Remove(int port) => inboxes.TryRemove(port, out _);
}

public sealed class InMemorySocket(InMemoryNetwork network, int port) : IPeerSocket
{
    readonly SocketAddress localAddress = new IPEndPoint(IPAddress.Loopback, port).Serialize();
    readonly IPEndPoint anyEndPoint = new(IPAddress.Any, 0);

    public int Port => port;
    public AddressFamily AddressFamily => AddressFamily.InterNetwork;

    public async ValueTask<int> ReceiveFromAsync(
        Memory<byte> buffer, SocketAddress address, CancellationToken cancellationToken)
    {
        var (data, from) = await network.Inbox(port).Reader.ReadAsync(cancellationToken);
        data.CopyTo(buffer);

        // the sender address must have the same bytes as the peer's EndPoint.Serialize()
        from.Buffer.Span[..from.Size].CopyTo(address.Buffer.Span);
        address.Size = from.Size;
        return data.Length;
    }

    public ValueTask<int> SendToAsync(
        ReadOnlyMemory<byte> buffer, SocketAddress socketAddress, CancellationToken cancellationToken)
    {
        var target = (IPEndPoint)anyEndPoint.Create(socketAddress);
        // copy: Backdash reuses the send buffer
        network.Inbox(target.Port).Writer.TryWrite((buffer.ToArray(), localAddress));
        return ValueTask.FromResult(buffer.Length);
    }

    public ValueTask<int> SendToAsync(
        ReadOnlyMemory<byte> buffer, EndPoint remoteEndPoint, CancellationToken cancellationToken) =>
        SendToAsync(buffer, remoteEndPoint.Serialize(), cancellationToken);

    public ValueTask<SocketReceiveFromResult> ReceiveAsync(
        Memory<byte> buffer, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public void Close() => network.Remove(port);
    public void Dispose() => Close();
}
```

Two sessions sharing the same `InMemoryNetwork`:

```csharp
InMemoryNetwork network = new();

var session1 = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(9000)
    .WithSocketFactory(network)
    .WithPlayers(NetcodePlayer.CreateLocal(), NetcodePlayer.CreateRemote(9001))
    .Build();

var session2 = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(9001)
    .WithSocketFactory(network)
    .WithPlayers(NetcodePlayer.CreateRemote(9000), NetcodePlayer.CreateLocal())
    .Build();
```

## Real-world examples

The [platform integrations](platform_networking.md) are complete transports that don't use IP addresses:

- [Backdash.Steamworks](https://github.com/Delta3-Studio/Backdash/tree/master/src/Backdash.Steamworks): an
  `IPeerSocket` that polls Steam from the receive loop (Steam is thread-safe).
- [Backdash.EOS](https://github.com/Delta3-Studio/Backdash/tree/master/src/Backdash.EOS): a queued
  `MessagePeerSocket`, pumped on the game thread by its plugin (EOS is not thread-safe).

### `SteamSocket` of Backdash.Gns

[Backdash.Gns](https://github.com/nalchi-net/Backdash.Gns) replaces UDP with Steam Networking Messages. It is a good
reference for a transport that does not use IP addresses. Setup and usage are described in
[Plugins](plugins.md#steam-networking-with-backdashgns). The main points of its transport:

- **Endpoint**: [`SteamEndPoint`](https://github.com/nalchi-net/Backdash.Gns/blob/main/Backdash.Gns/SteamEndPoint.cs)
  derives from `EndPoint`, returns `AddressFamily.Unspecified`, and its `Serialize()` copies the
  `SteamNetworkingIdentity` bytes into a `SocketAddress`. The identity bytes that are not in use are zeroed, because
  Backdash compares addresses byte by byte.
- **Receive address size**: the extension method sets
  [`ReceiveSocketAddressSize`](xref:Backdash.Options.ProtocolOptions.ReceiveSocketAddressSize) to the size of a
  `SteamNetworkingIdentity`, so received addresses compare equal to serialized endpoints.
- **Factory**: [`SteamSocketFactory`](https://github.com/nalchi-net/Backdash.Gns/blob/main/Backdash.Gns/SteamSocketFactory.cs)
  ignores the options and creates a `SteamSocket` with the port as the Steam **channel**. It throws if the Steam API is
  not initialized.
- **Send**: [`SteamSocket.SendToAsync`](https://github.com/nalchi-net/Backdash.Gns/blob/main/Backdash.Gns/SteamSocket.cs)
  reads the identity back from the `SocketAddress` bytes and calls `SendMessageToUser` with
  `UnreliableNoNagle | AutoRestartBrokenSession`. Transient failures (no connection yet, queue full, ...) return
  `buffer.Length` and count the packet as dropped, like a lost UDP datagram, so they don't fill the log. Other failures
  return a faulted task with `SteamEResultException` (that one message is logged and dropped).
- **Receive**: Steam has no awaitable receive, so `ReceiveFromAsync` polls `ReceiveMessagesOnChannel`. It spins for a
  few iterations, then waits on a `SemaphoreSlim` that is released by `Update()` (once per frame) or times out after a
  short poll interval. This avoids busy-waiting on a thread-pool thread. Messages larger than the buffer are dropped
  instead of throwing, because an exception would stop the receive loop (see [Errors and cancellation](#errors-and-cancellation)).
  It copies the payload into the buffer, writes the sender's identity into the `SocketAddress`, and releases the Steam
  message.
- **Other members**: `ReceiveAsync` returns a `SteamEndPoint`, `SendToAsync(EndPoint)` accepts a `SteamEndPoint`.
  After `Close()`, sends fail with `ObjectDisposedException`, which stops the send loop.
- **Lifecycle**: work that does not belong in the socket (accepting and closing Steam message sessions per peer) is in
  `SteamSessionPlugin`, a [plugin](plugins.md) registered together with the factory.

## Default UDP settings

When you keep the default transport, these options affect it:

| Option | Default | Description |
|---|---|---|
| [`NetcodeOptions.LocalPort`](xref:Backdash.Options.NetcodeOptions.LocalPort) / [`WithPort`](xref:Backdash.NetcodeSessionBuilder%601.WithPort*) | free port | UDP port to bind. |
| [`NetcodeOptions.UseIPv6`](xref:Backdash.Options.NetcodeOptions.UseIPv6) / [`WithIPv6`](xref:Backdash.NetcodeSessionBuilder%601.WithIPv6*) | `false` | Bind to `IPAddress.IPv6Any` instead of `IPAddress.Any`. |
| [`ProtocolOptions.UdpPacketBufferSize`](xref:Backdash.Options.ProtocolOptions.UdpPacketBufferSize) | `4096` | Size of the send and receive buffers. |
| [`ProtocolOptions.MaxPackageQueue`](xref:Backdash.Options.ProtocolOptions.MaxPackageQueue) | `64` | Outgoing queue length. When it is full, the oldest message is dropped. |
| [`ProtocolOptions.ReceiveSocketAddressSize`](xref:Backdash.Options.ProtocolOptions.ReceiveSocketAddressSize) | `0` (maximum for the address family) | Size of the receive `SocketAddress`. |

[`UdpSocket`](xref:Backdash.Network.Client.UdpSocket) is public. Its constructors accept an `IPEndPoint`, an
`IPAddress` and port, a port and IPv6 flag, or a host name and port. Use them from a factory delegate to customize
binding without writing a new transport. It creates a non-blocking socket with `ReuseAddress` enabled. On Windows, it
also ignores ICMP "port unreachable" resets, so that one unreachable peer does not break the receive loop.

## See also

- [Plugins](plugins.md): session lifecycle hooks and the Steam integration.
- [Platform Networking](platform_networking.md): Steam and Epic Online Services.
- [Configuration](configuration.md): all builder and `ServicesConfig` options.
- [Network Testing](network_testing.md): simulating network conditions.
- [Troubleshooting](troubleshooting.md)
