# Connection Events and Network Stats

A remote session talks to its peers in the background, but your game is told about everything that happens through
the [`INetcodeSessionHandler`](xref:Backdash.INetcodeSessionHandler) callbacks. This page covers:

- the peer events raised while connecting, synchronizing, and disconnecting
- how disconnection works and what your simulation sees afterward
- how to read connection status and network statistics for a HUD or debug overlay
- input delay (fixed and dynamic) and time synchronization

> [!NOTE]
> Peer events and time sync callbacks are raised only by online sessions
> ([`SessionMode.Remote`](xref:Backdash.SessionMode) and [`SessionMode.Spectator`](xref:Backdash.SessionMode)).
> Local, SyncTest, and Replay sessions never call
> [`OnPeerEvent`](xref:Backdash.INetcodeSessionHandler.OnPeerEvent*) or
> [`TimeSync`](xref:Backdash.INetcodeSessionHandler.TimeSync*). See [Session Modes](session_modes.md).

## Peer events

Backdash reports connection changes through
[`INetcodeSessionHandler.OnPeerEvent`](xref:Backdash.INetcodeSessionHandler.OnPeerEvent*):

```csharp
void OnPeerEvent(NetcodePlayer player, in PeerEventInfo evt);
```

`player` is the [`NetcodePlayer`](xref:Backdash.NetcodePlayer) the event is about. It can be a remote player or a
spectator. In a spectator session, it is the host you are watching.
[`PeerEventInfo`](xref:Backdash.PeerEventInfo) carries the event [`Type`](xref:Backdash.PeerEventInfo.Type) and, for
some events, a payload. Only the payload that matches `Type` holds meaningful data.

The protocol code (running in the background) queues the events. The session delivers them on your game thread when
you call [`BeginFrame`](xref:Backdash.INetcodeSession.BeginFrame*), so it is safe to touch game objects from the
handler.

| [`PeerEvent`](xref:Backdash.PeerEvent) | Payload                                                                                            | When it is raised                                                                                                                                                                                     |
|----------------------------------------|----------------------------------------------------------------------------------------------------|-------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| `Connected`                            | none                                                                                               | The first valid synchronization reply from the peer arrives (the handshake succeeded). Raised once per connection.                                                                                   |
| `Synchronizing`                        | [`Synchronizing`](xref:Backdash.SynchronizingEventInfo): `CurrentStep`, `TotalSteps`, `Ping`       | After each synchronization round trip except the last. `TotalSteps` is [`NumberOfSyncRoundTrips`](xref:Backdash.Options.ProtocolOptions.NumberOfSyncRoundTrips). `Ping` is the last round trip in ms. |
| `Synchronized`                         | [`Synchronized`](xref:Backdash.SynchronizedEventInfo): `Ping`                                      | All round trips completed. `Ping` is the average round trip time in ms. In a spectator session, this also starts the session.                                                                        |
| `SynchronizationFailure`               | none                                                                                               | The peer did not answer after [`MaxSyncRetries`](xref:Backdash.Options.ProtocolOptions.MaxSyncRetries) synchronization requests.                                                                      |
| `ConnectionInterrupted`                | [`ConnectionInterrupted`](xref:Backdash.ConnectionInterruptedEventInfo): `DisconnectTimeout`       | No packet arrived from a running peer for [`DisconnectNotifyStart`](xref:Backdash.Options.ProtocolOptions.DisconnectNotifyStart). Also raised when a connection begins a graceful shutdown.            |
| `ConnectionResumed`                    | none                                                                                               | A packet arrives again after `ConnectionInterrupted`.                                                                                                                                                 |
| `Disconnected`                         | none                                                                                               | The peer timed out, asked to disconnect, or was disconnected locally. See [Disconnection](#disconnection).                                                                                            |
| `ChecksumMismatch`                     | [`ChecksumMismatch`](xref:Backdash.ChecksumMismatchEventInfo): `MismatchFrame`, `LocalChecksum`, `RemoteChecksum` | The periodic consistency check found that a confirmed frame has a different state checksum on the two peers (a desync).                                                                |

`PeerEventInfo` and its payloads override `ToString()`, so `$"{evt}"` is a convenient way to log any event.

### Synchronization

When a remote session starts, it exchanges a number of round trips with every peer before the game begins:

1. `Connected` is raised once the peer answers.
2. `Synchronizing` is raised for each round trip. Use `CurrentStep / (float)TotalSteps` as a progress bar.
3. `Synchronized` is raised when that peer is ready.
4. [`OnSessionStart`](xref:Backdash.INetcodeSessionHandler.OnSessionStart*) is called once every peer is synchronized.

If a remote **player** fails to synchronize (`SynchronizationFailure`), the session does not start. Show an error and
dispose of the session, or let the player retry. A **spectator** that fails is removed from the session. In a spectator
session, failing to synchronize with the host closes the session.

The synchronization timing is controlled by [`ProtocolOptions`](xref:Backdash.Options.ProtocolOptions):
`NumberOfSyncRoundTrips` (default `10`), `MaxSyncRetries` (default `64`), `SyncFirstRetryInterval` (default `500ms`), and
`SyncRetryInterval` (default `1000ms`). See [Configuration](configuration.md).

### Checksum mismatch

`ChecksumMismatch` means the two simulations diverged. The game can no longer be trusted, so the remote session closes
itself after raising this event (if the peer is a spectator, only that spectator is removed). Log the payload together
with your state for that frame and fix the source of non-determinism. The consistency check is configured with
`ConsistencyCheckEnabled`, `ConsistencyCheckInterval`, `ConsistencyCheckDistance`, and `ConsistencyCheckTimeout` in
[`ProtocolOptions`](xref:Backdash.Options.ProtocolOptions).

> [!TIP]
> The best way to find desyncs is before they reach the network. See
> [Use SyncTest to Find Desynchronization](troubleshooting.md#use-synctest-to-find-desynchronization).

## Disconnection

### Timeouts

Every running connection tracks the time since the last packet it received from the peer. Packets arrive constantly
during a match, and keep-alive packets are sent when there is nothing else to send
([`KeepAliveInterval`](xref:Backdash.Options.ProtocolOptions.KeepAliveInterval), default `200ms`).

| Option                                                                                        | Default  | Meaning                                                                                     |
|-----------------------------------------------------------------------------------------------|----------|---------------------------------------------------------------------------------------------|
| [`DisconnectNotifyStart`](xref:Backdash.Options.ProtocolOptions.DisconnectNotifyStart)        | `750ms`  | Silence before `ConnectionInterrupted` is raised.                                           |
| [`DisconnectTimeout`](xref:Backdash.Options.ProtocolOptions.DisconnectTimeout)                | `5000ms` | Silence before the peer is disconnected and `Disconnected` is raised.                       |
| [`DisconnectTimeoutEnabled`](xref:Backdash.Options.ProtocolOptions.DisconnectTimeoutEnabled)  | `true`   | When `false` (or `DisconnectTimeout` is zero), peers are never disconnected automatically.   |

`DisconnectNotifyStart` must be smaller than `DisconnectTimeout`. The `DisconnectTimeout` in the
`ConnectionInterrupted` payload is the time left before the disconnection
(`DisconnectTimeout - DisconnectNotifyStart`), so you can show a countdown.

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithDisconnectNotifyStart(TimeSpan.FromSeconds(2))
    .WithDisconnectTimeout(TimeSpan.FromSeconds(5))
    // ...
    .Build();
```

The sequence for a peer whose connection drops is:

1. `ConnectionInterrupted` after `DisconnectNotifyStart` of silence.
2. Either `ConnectionResumed`, when packets arrive again, or
3. `Disconnected` after `DisconnectTimeout` of silence.

> [!NOTE]
> While a peer is interrupted, its [`GetPlayerStatus`](xref:Backdash.INetcodeSession.GetPlayerStatus*) is still
> `Connected`. The session keeps predicting the peer's inputs until the prediction window is full. After that,
> [`AddLocalInput`](xref:Backdash.INetcodeSession%601.AddLocalInput*) returns
> [`ResultCode.PredictionThreshold`](xref:Backdash.ResultCode) and your game should stop advancing frames until the
> peer comes back or is disconnected.

A peer that closes its session or drops you stops sending packets, so in most cases you notice it through these
timeouts. A connection can also be closed for other reasons:

- The peer's input messages carry a disconnect request.
- A consistency check request goes unanswered for longer than
  [`ConsistencyCheckTimeout`](xref:Backdash.Options.ProtocolOptions.ConsistencyCheckTimeout).
- In a spectator session, no input arrives from the host for `DisconnectTimeout`. In this case the session closes.

### Disconnecting a player yourself

Call [`DisconnectPlayer`](xref:Backdash.INetcodeSession.DisconnectPlayer*) to drop a remote player, for example when
your matchmaking service tells you the player left or was kicked:

```csharp
session.DisconnectPlayer(remotePlayer);
```

Only players of type [`PlayerType.Remote`](xref:Backdash.PlayerType) are affected. Calling it for a local player, or
for a player that is already disconnected, does nothing. You receive `Disconnected` for that player right away, and the
connection to it is closed after [`ShutdownTime`](xref:Backdash.Options.ProtocolOptions.ShutdownTime) (default
`100ms`). The other peer stops receiving packets from you and detects the disconnection through its own timeouts.

### What the game sees after a disconnection

When a remote player is disconnected, the session marks its input queue as disconnected from the last frame it
received from that player. If your simulation is already past that frame, the session rolls back and resimulates from
it. From then on, the inputs for that player are:

- [`SynchronizedInput<TInput>.Disconnected`](xref:Backdash.SynchronizedInput%601.Disconnected) is `true`
- [`SynchronizedInput<TInput>.Input`](xref:Backdash.SynchronizedInput%601.Input) is `default(TInput)`

The other players keep playing. Use the `Disconnected` flag to decide what a disconnected character does, for example
standing still, being controlled by an AI, or being removed from the match:

```csharp
session.SynchronizeInputs();

var inputs = session.CurrentSynchronizedInputs;
for (var i = 0; i < inputs.Length; i++)
{
    if (inputs[i].Disconnected)
        gameState.Ships[i].Freeze(); // your game logic
    else
        gameState.Ships[i].Update(inputs[i].Input);
}
```

> [!WARNING]
> Make that decision from the `Disconnected` flag inside your simulation, not from `OnPeerEvent`. The flag is part of
> the synchronized input, so all peers see the change on the same frame and stay deterministic. The peer event is
> only a notification, and each peer receives it at a different time.

> [!TIP]
> Your handler can receive `Disconnected` more than once for the same player, and a late `ConnectionInterrupted` may
> follow it during the graceful shutdown. Treat `Disconnected` as final and ignore later events for that player.

## Player connection status

[`INetcodeSession.GetPlayerStatus`](xref:Backdash.INetcodeSession.GetPlayerStatus*) returns the current
[`PlayerConnectionStatus`](xref:Backdash.Network.PlayerConnectionStatus) of a player. Use it when you want to draw the
status every frame instead of tracking events:

| Status         | Meaning                                                                       |
|----------------|-------------------------------------------------------------------------------|
| `Unknown`      | The player is not part of this session.                                       |
| `Local`        | A local player.                                                               |
| `Syncing`      | A remote peer that is still synchronizing.                                    |
| `Connected`    | A running remote peer (also while its connection is interrupted).             |
| `Disconnected` | A remote peer or spectator that was disconnected or removed from the session. |

```csharp
foreach (var player in session.GetPlayers())
{
    if (player.IsRemote())
        DrawStatus(player, session.GetPlayerStatus(player));
}
```

## Network stats

### Session-wide values

[`INetcodeSession`](xref:Backdash.INetcodeSession) also implements
[`INetcodeSessionInfo`](xref:Backdash.INetcodeSessionInfo), which exposes a few values that are cheap to read every
frame:

| Property                                                                    | Description                                                                                                                                                                                 |
|-----------------------------------------------------------------------------|---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| [`MaxPing`](xref:Backdash.INetcodeSessionInfo.MaxPing)                      | Highest round trip time, in milliseconds, among the remote players.                                                                                                                         |
| [`FramesBehind`](xref:Backdash.INetcodeSessionInfo.FramesBehind)            | Current frame minus the last confirmed frame: the number of frames that are still predicted and may be rolled back.                                                                         |
| [`RollbackFrames`](xref:Backdash.INetcodeSessionInfo.RollbackFrames)        | A smoothed `FramesBehind`, updated each frame. Use it as a "rollback" indicator. The smoothing is set with [`RollbackFramesSmoothFactor`](xref:Backdash.Options.NetcodeOptions.RollbackFramesSmoothFactor) (default `0.2`). |
| [`DynamicFrameDelay`](xref:Backdash.INetcodeSessionInfo.DynamicFrameDelay)  | Input delay currently added by [dynamic frame delay](#dynamic-frame-delay).                                                                                                                 |
| [`CurrentFrame`](xref:Backdash.INetcodeSessionInfo.CurrentFrame)            | The current frame.                                                                                                                                                                          |

The SpaceWar sample draws its stats line from these values:

```csharp
var info = session.GetInfo();
var stats = $"ping: {info.MaxPing:f2}ms  rollback: {info.RollbackFrames.Frames}  delay: {info.DynamicFrameDelay.Frames}";
```

### Per-peer values

Each [`NetcodePlayer`](xref:Backdash.NetcodePlayer) has a
[`NetworkStats`](xref:Backdash.NetcodePlayer.NetworkStats) object of type
[`PeerNetworkStats`](xref:Backdash.PeerNetworkStats). This object is not updated automatically by default. Fill it
in one of two ways:

- Call [`UpdateNetworkStats(player)`](xref:Backdash.INetcodeSession.UpdateNetworkStats*) whenever you want fresh
  values. It returns `false` (and sets `Valid` to `false`) for local players, unknown players, and while the session is
  still synchronizing.
- Enable [`RemotePlayerStatsEnabled`](xref:Backdash.Options.ProtocolOptions.RemotePlayerStatsEnabled) with
  [`WithPlayerStats()`](xref:Backdash.NetcodeSessionBuilder%601.WithPlayerStats*). The session then updates the stats
  of every running remote peer on each frame.

| Field                                                                         | Description                                                                                                         |
|-------------------------------------------------------------------------------|---------------------------------------------------------------------------------------------------------------------|
| [`Valid`](xref:Backdash.PeerNetworkStats.Valid)                               | `true` if the last update succeeded.                                                                                |
| [`Ping`](xref:Backdash.PeerNetworkStats.Ping)                                 | Round trip time in milliseconds, measured every [`QualityReportInterval`](xref:Backdash.Options.ProtocolOptions.QualityReportInterval) (default `1s`). |
| [`LocalFramesBehind`](xref:Backdash.PeerNetworkStats.LocalFramesBehind)       | Local frame advantage estimate: how many frames this client is behind the peer (positive means the peer is ahead).  |
| [`RemoteFramesBehind`](xref:Backdash.PeerNetworkStats.RemoteFramesBehind)     | The same estimate as reported by the peer: how many frames the peer is behind this client.                          |
| [`PendingInputCount`](xref:Backdash.PeerNetworkStats.PendingInputCount)       | Local inputs sent to the peer but not yet acknowledged.                                                             |
| [`LastAckedFrame`](xref:Backdash.PeerNetworkStats.LastAckedFrame)             | Last frame of local input that the peer acknowledged.                                                               |
| [`Send`](xref:Backdash.PeerNetworkStats.Send) / [`Received`](xref:Backdash.PeerNetworkStats.Received) | Traffic data, see below.                                                                     |

`Send` and `Received` are [`PackagesInfo`](xref:Backdash.PeerNetworkStats.PackagesInfo) objects. `LastFrame` (the last
input frame sent or received) is always filled. The traffic fields need package stats, enabled with
[`WithNetworkPackageStats()`](xref:Backdash.NetcodeSessionBuilder%601.WithNetworkPackageStats*)
([`NetworkPackageStatsEnabled`](xref:Backdash.Options.ProtocolOptions.NetworkPackageStatsEnabled)). They are
recalculated every [`NetworkPackageStatsInterval`](xref:Backdash.Options.ProtocolOptions.NetworkPackageStatsInterval)
(default `1s`):

| Field               | Description                                                                                                 |
|---------------------|-------------------------------------------------------------------------------------------------------------|
| `TotalBytes`        | Total bytes transferred, including an estimate of the UDP/IP headers ([`ByteSize`](xref:Backdash.Data.ByteSize)). |
| `Count`             | Total number of packets.                                                                                    |
| `PackagesPerSecond` | Average packets per second since the connection started.                                                    |
| `Bandwidth`         | Average bytes per second since the connection started ([`ByteSize`](xref:Backdash.Data.ByteSize)).          |
| `LastTime`          | Time elapsed since the last packet.                                                                         |

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPlayerStats()          // update NetcodePlayer.NetworkStats every frame
    .WithNetworkPackageStats()  // also fill Send/Received traffic data
    // ...
    .Build();

// in your debug overlay
var peer = remotePlayer.NetworkStats;
if (peer.Valid)
{
    DrawText($"ping: {peer.Ping:f1}ms advantage: {peer.LocalFramesBehind.Frames}");
    DrawText($"out: {peer.Send.Bandwidth.KibiBytes:f2} KiB/s in: {peer.Received.Bandwidth.KibiBytes:f2} KiB/s");
}
```

> [!NOTE]
> Package stats add some work for every packet. Enable them for development builds and debug overlays. The
> ConsoleGame sample shows all of these fields in its debug view.

## Input delay

Input delay makes your local inputs take effect a few frames later. That gives remote inputs more time to arrive, so
fewer frames are mispredicted and rolled back, at the cost of responsiveness. The total input delay for a local player
is the sum of a fixed part and a dynamic part:

- [`NetcodePlayer.InputFixedDelay`](xref:Backdash.NetcodePlayer.InputFixedDelay): set by configuration or by your game.
- [`NetcodePlayer.InputDynamicDelay`](xref:Backdash.NetcodePlayer.InputDynamicDelay): set by the session from the ping.
- [`NetcodePlayer.InputDelay`](xref:Backdash.NetcodePlayer.InputDelay): the total currently applied.

### Fixed frame delay

Set the initial value with [`InputDelayFrames`](xref:Backdash.Options.NetcodeOptions.InputDelayFrames) (default `2`)
or [`WithInputDelayFrames`](xref:Backdash.NetcodeSessionBuilder%601.WithInputDelayFrames*). Change it at runtime with
[`SetFrameDelay`](xref:Backdash.INetcodeSession.SetFrameDelay*), for example from an options menu:

```csharp
session.SetFrameDelay(localPlayer, 3); // a single local player
session.SetFrameDelay(3);              // every local player
```

Delay applies only to local players. Values for remote players are ignored.

> [!WARNING]
> [`InputQueueLength`](xref:Backdash.Options.NetcodeOptions.InputQueueLength) must be at least
> `PredictionFrames + InputDelayFrames + MaxDynamicFrameDelay + 1`. This is checked when the session is built, but not
> when you call `SetFrameDelay`. If you let players raise the delay at runtime, size `InputQueueLength` for the
> largest delay you allow.

### Dynamic frame delay

Dynamic frame delay is **enabled by default** in remote sessions. On every frame, the session sets the dynamic delay
for all local players to:

```
min(floor(MaxPing / DynamicFrameDelayPing), MaxDynamicFrameDelay)
```

| Option                                                                                         | Default | Builder                                                                                          |
|------------------------------------------------------------------------------------------------|---------|--------------------------------------------------------------------------------------------------|
| [`DynamicFrameDelayEnabled`](xref:Backdash.Options.NetcodeOptions.DynamicFrameDelayEnabled)    | `true`  | `Configure(o => o.DynamicFrameDelayEnabled = false)`                                             |
| [`DynamicFrameDelayPing`](xref:Backdash.Options.NetcodeOptions.DynamicFrameDelayPing)          | `100`   | [`WithDynamicFrameDelayPing`](xref:Backdash.NetcodeSessionBuilder%601.WithDynamicFrameDelayPing*) |
| [`MaxDynamicFrameDelay`](xref:Backdash.Options.NetcodeOptions.MaxDynamicFrameDelay)            | `5`     | [`WithMaxDynamicFrameDelay`](xref:Backdash.NetcodeSessionBuilder%601.WithMaxDynamicFrameDelay*)   |

With the defaults, each full 100ms of round trip time adds one frame of delay, up to 5 frames, on top of the fixed
delay. A 250ms ping adds 2 frames. Setting `DynamicFrameDelayPing` or `MaxDynamicFrameDelay` to `0` also disables the
feature. Read the current value from
[`INetcodeSessionInfo.DynamicFrameDelay`](xref:Backdash.INetcodeSessionInfo.DynamicFrameDelay).

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithInputDelayFrames(1)
    .WithDynamicFrameDelayPing(60)  // one extra frame for each 60ms of ping
    .WithMaxDynamicFrameDelay(3)    // never more than 3 extra frames
    // ...
    .Build();
```

> [!TIP]
> See [Tuning Your Application: Input Delay and Prediction](getting_started.md#tuning-your-application-input-delay-and-prediction)
> for guidance on choosing values.

## Time synchronization

Two peers start at slightly different times and may run at slightly different speeds. When one client keeps running
ahead of the other, the client that is behind has to roll back much more often, which is unfair and looks bad. Backdash
measures the frame advantage on both sides (the `LocalFramesBehind` and `RemoteFramesBehind` stats) and, when both
peers agree that this client is ahead, it calls
[`INetcodeSessionHandler.TimeSync`](xref:Backdash.INetcodeSessionHandler.TimeSync*):

```csharp
void TimeSync(FrameSpan framesAhead);
```

`framesAhead` is how many frames this client should give up so the other side can catch up. Your game should slow
down by that amount: keep calling [`BeginFrame`](xref:Backdash.INetcodeSession.BeginFrame*) and rendering, but **do
not advance the simulation** for that many frames (or that long).

The SpaceWar sample converts the frames to a duration and skips simulation updates until it elapses:

```csharp
TimeSpan sleepTime;

public void TimeSync(FrameSpan framesAhead) =>
    sleepTime = framesAhead.Duration();

public void Update(TimeSpan deltaTime)
{
    session.BeginFrame(); // keep the network running while waiting

    if (sleepTime > TimeSpan.Zero)
    {
        sleepTime -= deltaTime;
        return; // skip input and simulation for this tick
    }

    // read local input, AddLocalInput, SynchronizeInputs, simulate, AdvanceFrame...
}
```

With a fixed time step, you can count frames instead:

```csharp
int framesToSkip;

public void TimeSync(FrameSpan framesAhead) => framesToSkip = framesAhead.Frames;

void FixedUpdate()
{
    session.BeginFrame();

    if (framesToSkip > 0)
    {
        framesToSkip--;
        return;
    }

    // ...
}
```

The ConsoleGame sample simply blocks the thread with `Thread.Sleep(framesAhead.Duration())`. That works for a demo,
but it also freezes rendering and networking, so avoid it in a real game.

> [!NOTE]
> Skipping frames only on the client that is ahead is what makes time sync work. Do not call
> `AdvanceFrame` or `SynchronizeInputs` for the skipped frames.

### Tuning

The recommendation is computed from a window of recent frames and configured with
[`TimeSyncOptions`](xref:Backdash.Options.TimeSyncOptions) (`NetcodeOptions.TimeSync`), or with
[`ConfigureTimeSync`](xref:Backdash.NetcodeSessionBuilder%601.ConfigureTimeSync*):

| Option                                                                         | Default | Description                                                                                                       |
|--------------------------------------------------------------------------------|---------|-------------------------------------------------------------------------------------------------------------------|
| [`FrameWindowSize`](xref:Backdash.Options.TimeSyncOptions.FrameWindowSize)     | `40`    | Number of frames averaged to estimate the local and remote frame advantage.                                       |
| [`MinFrameAdvantage`](xref:Backdash.Options.TimeSyncOptions.MinFrameAdvantage) | `3`     | Smaller differences are ignored: `TimeSync` is not called.                                                        |
| [`MaxFrameAdvantage`](xref:Backdash.Options.TimeSyncOptions.MaxFrameAdvantage) | `9`     | Upper limit of `framesAhead` in a single call.                                                                    |
| [`RequireIdleInput`](xref:Backdash.Options.TimeSyncOptions.RequireIdleInput)   | `false` | Only recommend waiting when the recent local inputs did not change, so a pause does not break a motion input.     |
| [`MinUniqueFrames`](xref:Backdash.Options.TimeSyncOptions.MinUniqueFrames)     | `10`    | Number of recent inputs checked by `RequireIdleInput`.                                                            |

After a `TimeSync` call, the session waits
[`SynchronizationInterval`](xref:Backdash.Options.NetcodeOptions.SynchronizationInterval) (default `240`) frames before
it calls `TimeSync` again.

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .ConfigureTimeSync(o =>
    {
        o.MinFrameAdvantage = 2;
        o.RequireIdleInput = true;
    })
    // ...
    .Build();
```

## Example: connection status in the UI

This handler keeps a small status record per remote player and draws it every frame. It combines events, for
transitions and countdowns, with `GetPlayerStatus` and network stats, for current values.

```csharp
using Backdash;
using Backdash.Network;

public sealed class PeerStatus
{
    public string Text = "";
    public DateTime? DisconnectAt;
}

public sealed partial class MyGame : INetcodeSessionHandler
{
    readonly INetcodeSession<MyGameInput> session;
    readonly Dictionary<NetcodePlayer, PeerStatus> peers = [];

    public void OnPeerEvent(NetcodePlayer player, in PeerEventInfo evt)
    {
        if (player.IsSpectator()) return;

        if (!peers.TryGetValue(player, out var status))
            peers[player] = status = new();

        switch (evt.Type)
        {
            case PeerEvent.Connected:
                status.Text = "Connected";
                break;
            case PeerEvent.Synchronizing:
                var progress = evt.Synchronizing.CurrentStep / (float)evt.Synchronizing.TotalSteps;
                status.Text = $"Synchronizing {progress:P0}";
                break;
            case PeerEvent.Synchronized:
                status.Text = $"Ready (ping {evt.Synchronized.Ping:f0}ms)";
                break;
            case PeerEvent.SynchronizationFailure:
                status.Text = "Could not connect";
                break;
            case PeerEvent.ConnectionInterrupted:
                status.DisconnectAt = DateTime.UtcNow + evt.ConnectionInterrupted.DisconnectTimeout;
                break;
            case PeerEvent.ConnectionResumed:
                status.DisconnectAt = null;
                break;
            case PeerEvent.Disconnected:
                status.DisconnectAt = null;
                status.Text = "Disconnected";
                break;
            case PeerEvent.ChecksumMismatch:
                status.Text = $"Desync on frame {evt.ChecksumMismatch.MismatchFrame.Number}";
                break;
        }
    }

    // called by your renderer every frame
    void DrawPeerStatus()
    {
        foreach (var (player, status) in peers)
        {
            var text = session.GetPlayerStatus(player) switch
            {
                PlayerConnectionStatus.Connected when status.DisconnectAt is { } at =>
                    $"Connection lost, disconnecting in {Math.Max(0, (at - DateTime.UtcNow).TotalSeconds):f1}s",
                PlayerConnectionStatus.Connected when session.UpdateNetworkStats(player) =>
                    $"{player.NetworkStats.Ping:f0}ms",
                _ => status.Text,
            };

            DrawText($"P{player.Number}: {text}"); // your UI code
        }
    }

    // other INetcodeSessionHandler members...
}
```

> [!TIP]
> Keep this kind of data in your **non-game state**. It must never be saved in `SaveState` or affect the simulation.
> See [Isolate Game State from Non-Game State](troubleshooting.md#isolate-game-state-from-non-game-state).

## See also

- [Configuration](configuration.md) for all protocol and session options
- [Testing Under Bad Network Conditions](network_testing.md) to reproduce latency, jitter, and packet loss
- [Lobby](lobby.md) for connecting players over the internet
- [Logging](logging.md)
