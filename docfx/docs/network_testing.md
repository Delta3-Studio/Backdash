# Testing Under Bad Network Conditions

Rollback netcode is easy to get working on `localhost`, where the ping is close to zero and no packet is ever lost.
Real players have latency, jitter, and packet loss, and that is where bugs show up: desyncs that only happen after a
long rollback, UI that never handles a disconnection, or a game loop that ignores
[`TimeSync`](xref:Backdash.INetcodeSessionHandler.TimeSync*).

This page shows how to reproduce those conditions on a single machine:

- [simulated latency and jitter](#simulating-latency-and-jitter) built into Backdash
- [packet loss](#simulating-packet-loss) with a custom socket or an OS-level tool
- [running several local instances](#running-several-local-instances) of your game
- [random inputs](#random-inputs-for-soak-testing) for soak testing
- [automated tests and CI](#automated-tests-and-ci)

## Simulating latency and jitter

Backdash can delay the packets that a session sends. It is configured in
[`ProtocolOptions`](xref:Backdash.Options.ProtocolOptions):

| Option                                                                               | Default    | Description                                                                         |
|--------------------------------------------------------------------------------------|------------|-------------------------------------------------------------------------------------|
| [`NetworkFixedLatency`](xref:Backdash.Options.ProtocolOptions.NetworkFixedLatency)   | `0`        | Constant delay added to every outgoing packet.                                      |
| [`NetworkLatency`](xref:Backdash.Options.ProtocolOptions.NetworkLatency)             | `0`        | Variable delay (jitter range) added on top. It is shaped by `LatencyStrategy`.      |
| [`LatencyStrategy`](xref:Backdash.Options.ProtocolOptions.LatencyStrategy)           | `Gaussian` | How the variable delay is picked for each packet.                                   |

The delay of each packet is `NetworkFixedLatency + jitter`, where the jitter is calculated from `NetworkLatency`
according to the [`LatencyStrategy`](xref:Backdash.Network.LatencyStrategy):

| Strategy            | Jitter for `NetworkLatency = L`                                                  |
|---------------------|----------------------------------------------------------------------------------|
| `Constant`          | Always `L`.                                                                      |
| `Gaussian`          | Normally distributed around `L / 2`, clamped between `0` and `L`.                 |
| `ContinuousUniform` | Uniformly distributed between `L / 3` and `L`.                                    |

Use the builder methods:

```csharp
using Backdash;
using Backdash.Network;

var builder = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(port);

#if DEBUG
builder
    .WithFixedNetworkLatency(40)                             // 40ms on every packet
    .WithNetworkLatency(30, LatencyStrategy.ContinuousUniform); // plus 10..30ms of jitter
#endif

var session = builder
    .WithPlayers(players)
    .ForRemote()
    .Build();
```

[`WithNetworkLatency`](xref:Backdash.NetcodeSessionBuilder%601.WithNetworkLatency*) accepts a `TimeSpan` or
milliseconds, plus an optional strategy.
[`WithNetworkFixedLatency`](xref:Backdash.NetcodeSessionBuilder%601.WithNetworkFixedLatency*) takes a `TimeSpan`, and
[`WithFixedNetworkLatency`](xref:Backdash.NetcodeSessionBuilder%601.WithFixedNetworkLatency*) takes milliseconds.

Keep these points in mind when reading the numbers:

- **Only outgoing packets are delayed.** The delay is applied by the session that has the option set. If you set it on
  only one peer, the round trip time grows by that one delay. To simulate a symmetric link, set it on every instance.
  The ping reported in the stats is roughly the sum of both sides' delays.
- **Packets are not reordered.** Packets go out one at a time from a single send queue, so jitter makes delivery
  uneven but keeps the order.
- **It costs CPU.** The send loop busy-waits until each packet is due.
- **Very high latency can drop packets.** Delayed packets stay in the send queue. If it grows past
  [`MaxPackageQueue`](xref:Backdash.Options.ProtocolOptions.MaxPackageQueue) (default `64`), the oldest packets are
  discarded.

> [!WARNING]
> These options are for development only. Make sure they cannot be enabled in a release build, for example with
> `#if DEBUG` or a developer-only command line flag.

The SpaceWar sample has these calls commented out in `samples/SpaceWar/Program.cs`. Uncomment them to try it.

## Simulating packet loss

Backdash has no built-in packet loss option. You can add it in your own code with a custom socket, or outside your
process with an OS tool.

### With a custom socket

Sessions send and receive through an [`IPeerSocket`](xref:Backdash.Network.Client.IPeerSocket), which you can replace
with [`WithSocketFactory`](xref:Backdash.NetcodeSessionBuilder%601.WithSocketFactory*). A small decorator around the
default [`UdpSocket`](xref:Backdash.Network.Client.UdpSocket) can drop a percentage of the outgoing packets:

```csharp
using System.Net;
using System.Net.Sockets;
using Backdash.Network.Client;

public sealed class LossySocket(IPeerSocket inner, double lossRate) : IPeerSocket
{
    public AddressFamily AddressFamily => inner.AddressFamily;
    public int Port => inner.Port;

    public ValueTask<int> ReceiveFromAsync(
        Memory<byte> buffer, SocketAddress address, CancellationToken cancellationToken) =>
        inner.ReceiveFromAsync(buffer, address, cancellationToken);

    public ValueTask<SocketReceiveFromResult> ReceiveAsync(
        Memory<byte> buffer, CancellationToken cancellationToken) =>
        inner.ReceiveAsync(buffer, cancellationToken);

    public ValueTask<int> SendToAsync(
        ReadOnlyMemory<byte> buffer, SocketAddress socketAddress, CancellationToken cancellationToken) =>
        Drop()
            ? ValueTask.FromResult(buffer.Length) // pretend it was sent
            : inner.SendToAsync(buffer, socketAddress, cancellationToken);

    public ValueTask<int> SendToAsync(
        ReadOnlyMemory<byte> buffer, EndPoint remoteEndPoint, CancellationToken cancellationToken) =>
        Drop()
            ? ValueTask.FromResult(buffer.Length)
            : inner.SendToAsync(buffer, remoteEndPoint, cancellationToken);

    public void Update() => inner.Update();
    public void Close() => inner.Close();
    public void Dispose() => inner.Dispose();

    bool Drop() => Random.Shared.NextDouble() < lossRate;
}
```

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(port)
    .WithSocketFactory((port, options) => new LossySocket(new UdpSocket(port, options.UseIPv6), lossRate: 0.05))
    .WithPlayers(players)
    .ForRemote()
    .Build();
```

> [!NOTE]
> A dropped send must still return the full buffer length. The session expects every send to report the size of the
> packet it gave to the socket.

The same approach works for any other effect you want to simulate, such as duplicated packets or a link that goes
silent for a few seconds to test the [disconnect timeouts](connection_events.md#disconnection). See
[Custom Transport](custom_transport.md) for more about `IPeerSocket`.

> [!TIP]
> The Backdash repository has a complete in-memory network with latency, packet loss, and duplication that it uses to
> run real sessions in its tests: `tests/Backdash.Tests/TestUtils/Network/InMemoryNetwork.cs`. It needs no real
> sockets, which makes it a good starting point for your own automated tests.

### With OS-level tools

Tools that shape traffic at the operating system level work with any build of your game and affect every packet,
including the ones from a lobby or relay server. They are optional:

- **Windows:** [clumsy](https://jagt.github.io/clumsy/) can add lag, drop, throttle, duplicate, and reorder packets.
  Use a filter such as `udp and udp.DstPort >= 9000 and udp.DstPort <= 9010` to affect only your game ports.
- **Linux:** `tc` with the `netem` queue discipline. For example, on the loopback interface:

  ```bash
  # 50ms +/- 10ms of delay and 2% packet loss
  sudo tc qdisc add dev lo root netem delay 50ms 10ms loss 2%

  # remove it when you are done
  sudo tc qdisc del dev lo root
  ```

  This affects **all** loopback traffic on the machine, not only your game.
- **macOS:** the Network Link Conditioner (part of Apple's Additional Tools for Xcode) provides similar profiles.

## Running several local instances

To test a remote session on one machine, run one game process for each player. Each process binds a different UDP
port, and the players address each other through `127.0.0.1`.

Make the port and the peers configurable from the command line. The SpaceWar sample (`samples/SpaceWar/Program.cs`)
uses this format:

```
SpaceWar <local port> <number of players> <player 1> <player 2> ...
```

Each player argument is `local`, the `ip:port` of a remote player, or `s:ip:port` for a spectator. A spectator instance
uses `spectate <host ip:port>` instead. For example, two players and a spectator watching player 1:

```bash
dotnet run --project samples/SpaceWar -- 9000 2 local 127.0.0.1:9001 s:127.0.0.1:9100
dotnet run --project samples/SpaceWar -- 9001 2 127.0.0.1:9000 local
dotnet run --project samples/SpaceWar -- 9100 2 spectate 127.0.0.1:9000
```

Every instance must list the players in the same order. Only the `local` entry moves.

Ready-made launchers are in the repository:

- `samples/SpaceWar/scripts/windows/*.cmd` and `samples/SpaceWar/scripts/linux/*.sh`: 2, 3, or 4 players, with or
  without spectators, plus sync test and replay modes.
- `samples/ConsoleGame/start_2players*.cmd`: the console sample with 2 players and spectators.
- `samples/.run/`: JetBrains Rider run configurations, including the `SpaceWar P1+P2` compound configuration that
  starts both players together.

The same pattern in your own game:

```csharp
using Backdash;

// usage: MyGame <port> <remote port>
var port = int.Parse(args[0]);
var remotePort = int.Parse(args[1]);

// keep the same player order on every instance
NetcodePlayer[] players = port < remotePort
    ? [NetcodePlayer.CreateLocal(), NetcodePlayer.CreateRemote(remotePort)]
    : [NetcodePlayer.CreateRemote(remotePort), NetcodePlayer.CreateLocal()];

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(port)
    .WithPlayers(players)
    .WithFileLogWriter($"logs/player_{port}.log", append: false) // one log file per instance
    .ForRemote()
    .Build();
```

[`NetcodePlayer.CreateRemote(int port)`](xref:Backdash.NetcodePlayer.CreateRemote*) creates a remote player on
`127.0.0.1`. Writing one log file per instance makes it much easier to compare what each peer saw. See
[Logging](logging.md).

### What to look at

While the instances run with simulated latency or loss:

- Show `MaxPing`, `RollbackFrames`, and `DynamicFrameDelay` on screen, and enable
  [`WithPlayerStats()`](xref:Backdash.NetcodeSessionBuilder%601.WithPlayerStats*) and
  [`WithNetworkPackageStats()`](xref:Backdash.NetcodeSessionBuilder%601.WithNetworkPackageStats*) to see per-peer ping,
  frame advantage, packet rate, and bandwidth. See [Network stats](connection_events.md#network-stats).
- Watch for `ChecksumMismatch` peer events. Any mismatch is a determinism bug in your game.
- Make sure your game handles [`TimeSync`](connection_events.md#time-synchronization). Without it, one instance keeps
  running ahead and the other one rolls back far more.
- Test disconnections: close one instance, or freeze it in the debugger, and check that the others show
  `ConnectionInterrupted`, then `Disconnected`, and keep running. SpaceWar disconnects a player when you press the
  number keys `1` to `4`, which calls [`DisconnectPlayer`](xref:Backdash.INetcodeSession.DisconnectPlayer*).

> [!TIP]
> While you step through code in the debugger, the other instances stop receiving packets and will disconnect you
> after [`DisconnectTimeout`](xref:Backdash.Options.ProtocolOptions.DisconnectTimeout). Use
> `WithDisconnectTimeout(false)` in debug sessions to turn off the automatic disconnection.

## Random inputs for soak testing

Long sessions with constantly changing inputs cause many mispredictions and rollbacks, which is exactly what you want
when you hunt for determinism bugs.

### In a SyncTest session

A SyncTest session can replace the local inputs with generated ones. Set an
[`IInputGenerator<TInput>`](xref:Backdash.Synchronizing.Input.IInputGenerator%601) in
[`SyncTestOptions<TInput>`](xref:Backdash.Options.SyncTestOptions%601). When one is set, every call to
[`AddLocalInput`](xref:Backdash.INetcodeSession%601.AddLocalInput*) uses the generator's `Next()` value instead of the
input you passed.

- [`UseRandomInputProvider()`](xref:Backdash.Options.SyncTestOptions%601.UseRandomInputProvider*) uses
  [`RandomInputGenerator<TInput>`](xref:Backdash.Synchronizing.Input.RandomInputGenerator%601), which fills the whole
  input struct with random bytes.
- [`UseInputProvider<T>()`](xref:Backdash.Options.SyncTestOptions%601.UseInputProvider*) or the
  [`InputProvider`](xref:Backdash.Options.SyncTestOptions%601.InputProvider) property set your own generator.

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .ForSyncTest(options => options
        .CheckDistance(4)
        .UseRandomInputProvider())
    .Build();
```

Random bytes are not always valid inputs. A `bool` field can receive values other than `0` and `1`, and an enum can
receive undefined values, which your game may handle in unexpected ways. If that matters, write a generator that only
produces valid inputs:

```csharp
using Backdash.Synchronizing.Input;

public sealed class MyGameInputGenerator : IInputGenerator<MyGameInput>
{
    readonly Random random = new(42); // fixed seed: reproducible runs

    public MyGameInput Next()
    {
        MyGameInput input = MyGameInput.None;
        if (random.Next(2) == 0) input |= MyGameInput.Left;
        else if (random.Next(2) == 0) input |= MyGameInput.Right;
        if (random.Next(10) == 0) input |= MyGameInput.Fire;
        return input;
    }
}
```

```csharp
.ForSyncTest(options => options.UseInputProvider<MyGameInputGenerator>())
```

In the SpaceWar sample, run the `sync-test-auto` mode (for example, `start_sync_test_auto.cmd`) to see a SyncTest
session driven by random inputs.

### In a remote session

Input generators are used only by SyncTest sessions. To soak test real network play, add a "bot" switch to your own
input reading, and run several instances with it turned on and simulated latency or packet loss:

```csharp
var input = botMode ? inputGenerator.Next() : ReadKeyboard();
session.AddLocalInput(localPlayer, input);
```

This is safe because inputs are what Backdash synchronizes: the generator runs only on the machine that owns the
player, and the other peers receive the result. Combine it with the consistency check (enabled by default), and any
desync shows up as a `ChecksumMismatch` event.

## Automated tests and CI

A SyncTest session needs no network, runs as fast as you call it, and by default
([`ThrowOnDesync`](xref:Backdash.Options.SyncTestOptions%601.ThrowOnDesync)) throws a
[`NetcodeException`](xref:Backdash.Core.NetcodeException) from `AdvanceFrame` when a resimulated frame does not match.
That makes it a good fit for unit tests and CI: build a headless instance of your simulation, feed it generated inputs
for a few thousand frames, and let the exception fail the test.

```csharp
using var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPlayers(NetcodePlayer.CreateLocal(), NetcodePlayer.CreateLocal())
    .WithHandler(game) // your headless INetcodeSessionHandler
    .ForSyncTest(options => options
        .CheckDistance(8)
        .UseInputProvider<MyGameInputGenerator>())
    .Build();

game.Session = session;
session.Start();

for (var frame = 0; frame < 5_000; frame++)
    game.Update(); // BeginFrame, AddLocalInput, SynchronizeInputs, simulate, AdvanceFrame
```

See [Use SyncTest to Find Desynchronization](troubleshooting.md#use-synctest-to-find-desynchronization) for how to
configure the SyncTest session, log the mismatching states, and plug in a desync handler.

To go further, you can run several real remote sessions in the same test process, connected through an in-memory
socket factory with latency and packet loss, and then compare the state of every peer on confirmed frames. The
Backdash integration tests do exactly that in
`tests/Backdash.Tests/Specs/Integration/Session/RemoteSessionTests.cs`.

## See also

- [Connection Events and Network Stats](connection_events.md)
- [Custom Transport](custom_transport.md)
- [Logging](logging.md)
- [Best Practices and Troubleshooting](troubleshooting.md)
