# Session Modes

Every [`INetcodeSession<TInput>`](xref:Backdash.INetcodeSession%601) runs in one
[`SessionMode`](xref:Backdash.SessionMode). The mode decides which players the session accepts, where the inputs come
from and which features are available. Your game loop and your
[`INetcodeSessionHandler`](xref:Backdash.INetcodeSessionHandler) stay the same in every mode, so the same game code can
run an online match, a local match, a spectator view, a sync test or a replay.

| Mode        | Builder method   | Use it for                                      | Accepted players                    |
|-------------|------------------|-------------------------------------------------|-------------------------------------|
| `Remote`    | `ForRemote()`    | Online peer-to-peer matches (the default)       | Local, Remote and Spectator         |
| `Local`     | `ForLocal()`     | Offline matches with the same game loop         | Local                               |
| `Spectator` | `ForSpectator()` | Watching a match hosted by a remote peer        | None (players are created for you)  |
| `SyncTest`  | `ForSyncTest()`  | Finding desynchronization bugs during development | Local                             |
| `Replay`    | `ForReplay()`    | Playing back recorded confirmed inputs          | None (players are created for you)  |

The mode is chosen on the
[`NetcodeSessionBuilder<TInput>`](xref:Backdash.NetcodeSessionBuilder%601) with one of the `For*` methods, or with
[`WithMode`](xref:Backdash.NetcodeSessionBuilder%601.WithMode*). When no mode is set, the builder creates a `Remote`
session.

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(9001)
    .WithPlayers(localPlayer, remotePlayer)
    .ForRemote() // or ForLocal(), ForSpectator(..), ForSyncTest(..), ForReplay(..)
    .Build();
```

> [!NOTE]
> When a player can't be added to the session (for example a remote player in a `Local` session),
> [`Build`](xref:Backdash.NetcodeSessionBuilder%601.Build*) throws an `InvalidOperationException` with the
> [`ResultCode`](xref:Backdash.ResultCode) of the failure.

## Checking the mode at runtime

The current mode is available in [`Mode`](xref:Backdash.INetcodeSessionInfo.Mode).
[`INetcodeSession`](xref:Backdash.INetcodeSession) also has helper methods for it:

| Method                                                  | Returns `true` when the mode is |
|---------------------------------------------------------|---------------------------------|
| [`IsRemote()`](xref:Backdash.INetcodeSession.IsRemote*)       | `Remote`                  |
| [`IsLocal()`](xref:Backdash.INetcodeSession.IsLocal*)         | `Local`                   |
| [`IsSpectator()`](xref:Backdash.INetcodeSession.IsSpectator*) | `Spectator`               |
| [`IsSyncTest()`](xref:Backdash.INetcodeSession.IsSyncTest*)   | `SyncTest`                |
| [`IsReplay()`](xref:Backdash.INetcodeSession.IsReplay*)       | `Replay`                  |
| [`IsOnline()`](xref:Backdash.INetcodeSession.IsOnline*)       | `Remote` or `Spectator`   |

They are useful to share one game loop between modes. For example, to skip local input when there is no local player
and to enable debug keys only offline:

```csharp
void Update()
{
    session.BeginFrame();

    if (session.IsRemote() || session.IsLocal() || session.IsSyncTest())
        session.AddLocalInput(localPlayer, ReadControllerInput());

    if (session.SynchronizeInputs() is not ResultCode.Ok)
        return;

    AdvanceGameState(session.CurrentInputs);
    session.AdvanceFrame();
}
```

When [`IsReplay()`](xref:Backdash.INetcodeSession.IsReplay*) returns `true`, the compiler also knows that
[`ReplayController`](xref:Backdash.INetcodeSession.ReplayController) is not `null`.

## Remote

The `Remote` mode is the normal online peer-to-peer session. Every peer runs the full game, sends its local inputs to
the other peers, predicts the inputs that didn't arrive yet and rolls back when a prediction was wrong.

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(9001)
    .WithPlayers(
        NetcodePlayer.CreateLocal(),
        NetcodePlayer.CreateRemote(IPEndPoint.Parse("192.168.0.100:9001"))
    )
    .ForRemote()
    .Build();
```

- **Players:** local, remote and spectator players. The number of input players (local and remote) is limited by
  [`NumberOfPlayers`](xref:Backdash.Options.NetcodeOptions.NumberOfPlayers); the builder raises it when you pass more
  players than configured. A session supports up to 4 players and 32 spectators.
- **Network:** binds a UDP socket on [`LocalPort`](xref:Backdash.Options.NetcodeOptions.LocalPort) (a free port is
  picked when it is `0`), synchronizes with every peer before
  [`OnSessionStart`](xref:Backdash.INetcodeSessionHandler.OnSessionStart*) is called, and runs the
  [state consistency checks](state_management.md#network-consistency-checks).
- **Confirmed inputs:** supports the input listener and the confirmed input history
  ([`GetSavedInputs`](xref:Backdash.INetcodeSession%601.GetSavedInputs*)). See [Confirmed Inputs](confirmed_inputs.md).
- **Spectators:** can host spectators. See [Hosting spectators](#hosting-spectators).
- **State:** [`LoadSnapshot`](xref:Backdash.INetcodeSession.LoadSnapshot*) throws an `InvalidOperationException`. See
  [State Management](state_management.md).

## Local

The `Local` mode runs the same game loop without any networking: there are no predictions, no rollbacks and no
sockets. Use it for offline matches (e.g. versus mode on the same machine, training mode) so you don't need a second
code path for them.

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPlayerCount(2)
    .ForLocal()
    .Build();

// the session created two local players
var players = session.GetPlayers();
```

- **Players:** only local players. When you don't add any player, the builder adds one local player for each
  [`NumberOfPlayers`](xref:Backdash.Options.NetcodeOptions.NumberOfPlayers). Remote and spectator players are rejected
  with [`ResultCode.NotSupported`](xref:Backdash.ResultCode).
- **Confirmed inputs:** every frame is confirmed on [`AdvanceFrame`](xref:Backdash.INetcodeSession.AdvanceFrame*), so
  the input listener and the confirmed input history are supported. See [Confirmed Inputs](confirmed_inputs.md).
- **State:** the state is still saved every frame, so you can rewind with
  [`LoadFrame`](xref:Backdash.INetcodeSession.LoadFrame*) and use
  [`LoadSnapshot`](xref:Backdash.INetcodeSession.LoadSnapshot*). Passing `Frame.Null` to `LoadFrame` resets the session
  to frame `0`. Increase [`SaveStateCount`](xref:Backdash.Options.NetcodeOptions.SaveStateCount) to rewind further. See
  [State Management](state_management.md#loading-frames-and-snapshots).

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithSaveStateCount(120) // keep 2 seconds of states at 60 fps
    .ForLocal()
    .Build();

// ...

// rewind 5 frames
session.LoadFrame(session.CurrentFrame - 5);
```

## Spectator

A `Spectator` session connects to a peer of a running `Remote` session (the **host**) and receives the confirmed inputs
of all players from it. The spectator simulates the game with those inputs, so it never predicts or rolls back and
never sends inputs.

### Hosting spectators

On the host side, add a spectator player with the spectator's address to the `Remote` session, like any other player,
using [`NetcodePlayer.CreateSpectator`](xref:Backdash.NetcodePlayer.CreateSpectator*):

```csharp
// host session, on port 9001
var hostSession = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(9001)
    .WithPlayers(
        NetcodePlayer.CreateLocal(),
        NetcodePlayer.CreateRemote(IPEndPoint.Parse("192.168.0.100:9001")),
        NetcodePlayer.CreateSpectator(IPEndPoint.Parse("192.168.0.200:9100")) // spectator address
    )
    .ForRemote()
    .Build();
```

Spectators don't count as input players: they are listed by
[`GetSpectators`](xref:Backdash.INetcodeSession.GetSpectators*) and
[`NumberOfSpectators`](xref:Backdash.INetcodeSessionInfo.NumberOfSpectators), not by `GetPlayers`.

> [!WARNING]
> Spectators can only be added before the session finishes synchronizing with its peers. After that,
> [`AddPlayer`](xref:Backdash.INetcodeSession.AddPlayer*) returns
> [`ResultCode.AlreadySynchronized`](xref:Backdash.ResultCode) for a spectator.

The host sends each spectator the inputs of every frame confirmed by all players. A spectator that falls behind more
than [`InputQueueLength`](xref:Backdash.Options.NetcodeOptions.InputQueueLength) frames can't catch up anymore and is
disconnected. A spectator connection that fails to synchronize, disconnects or fails a consistency check is removed
from the host without affecting the match.

### Connecting as a spectator

On the spectator side, build a session with
[`ForSpectator`](xref:Backdash.NetcodeSessionBuilder%601.ForSpectator*) and the host address. The spectator port must
be the one given to the host in `CreateSpectator`:

```csharp
var spectatorSession = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(9100)        // the port the host knows for this spectator
    .WithPlayerCount(2)    // same number of players of the match
    .ForSpectator(IPEndPoint.Parse("192.168.0.10:9001")) // host address
    .Build();
```

`ForSpectator` has overloads that take an `EndPoint`, an `IPAddress` and a port, only a port (host on localhost), or a
callback to configure [`SpectatorOptions`](xref:Backdash.Options.SpectatorOptions):

```csharp
var spectatorSession = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(9100)
    .ForSpectator(options =>
    {
        options.HostAddress = IPAddress.Parse("192.168.0.10");
        options.HostPort = 9001;
    })
    .Build();
```

| Option         | Description                                                                 | Default                 |
|----------------|-----------------------------------------------------------------------------|-------------------------|
| `HostAddress`  | Host IP address.                                                            | `IPAddress.Loopback`    |
| `HostPort`     | Host port.                                                                  | `9000`                  |
| `HostEndPoint` | Host endpoint. When set, it is used instead of `HostAddress` and `HostPort`. | `null`                 |

### Spectator behavior

- **Players:** the session creates the player list for you;
  [`AddPlayer`](xref:Backdash.INetcodeSession.AddPlayer*) returns `ResultCode.NotSupported`. The players are of type
  `Remote`, so there is no local player to send input for. Calling
  [`AddLocalInput`](xref:Backdash.INetcodeSession%601.AddLocalInput*) does nothing.
- **Inputs:** [`SynchronizeInputs`](xref:Backdash.INetcodeSession%601.SynchronizeInputs*) returns
  `ResultCode.NotSynchronized` until the spectator is synchronized with the host and `ResultCode.NotReady` when the
  inputs for the current frame didn't arrive yet. Only advance the game when it returns `ResultCode.Ok`.
- **Connection:** [`OnSessionStart`](xref:Backdash.INetcodeSessionHandler.OnSessionStart*) is called once the
  spectator is synchronized with the host. Peer events of the host connection are sent to
  [`OnPeerEvent`](xref:Backdash.INetcodeSessionHandler.OnPeerEvent*). The session closes when the synchronization
  fails, when a consistency check fails, or when no input arrives from the host for
  [`DisconnectTimeout`](xref:Backdash.Options.ProtocolOptions.DisconnectTimeout).
- **Not supported:** the input listener, the confirmed input history, frame delay and
  [`LoadSnapshot`](xref:Backdash.INetcodeSession.LoadSnapshot*) (it throws an `InvalidOperationException`).

## SyncTest

The `SyncTest` mode is a development tool. It runs locally and forces rollbacks every frame, comparing the checksum of
each re-simulated frame with the original one. A mismatch means part of your simulation isn't deterministic or isn't
saved and loaded correctly.

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .ForSyncTest(options => options
        .CheckDistance(2)
        .UseRandomInputProvider()
    )
    .Build();
```

- **Players:** local players. As in `Local` mode, one local player for each
  [`NumberOfPlayers`](xref:Backdash.Options.NetcodeOptions.NumberOfPlayers) is added when you don't add any.
- **Options:** [`SyncTestOptions<TInput>`](xref:Backdash.Options.SyncTestOptions%601) configures the rollback
  distance, the desync handler, the state string parser and an optional input generator.
  `CheckDistanceFrames` must be lower than the number of saved states (see
  [State Management](state_management.md#how-many-states-are-kept)), or the builder throws.
- **Not supported:** the input listener and the confirmed input history.

See [Use SyncTest to Find Desynchronization](troubleshooting.md#use-synctest-to-find-desynchronization) for a complete
guide, and [State Management](state_management.md#viewing-the-state) for the `CreateState` callback used
to print the states on a desync.

## Replay

The `Replay` mode plays back a list of confirmed inputs recorded from another session, for example with the confirmed
input history. See [Confirmed Inputs and Replays](confirmed_inputs.md) for how to record them.

```csharp
var replay = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPlayerCount(2) // same number of players of the recorded session
    .ForReplay(options => options.WithInputsFile("match.inputs"))
    .Build();
```

[`SessionReplayOptions<TInput>`](xref:Backdash.Options.SessionReplayOptions%601) sets where the inputs come from:

| Method                                       | Input source                                                                                                 |
|----------------------------------------------|--------------------------------------------------------------------------------------------------------------|
| `WithInputsFile(string)`                     | A file with the compressed inputs, as written from `GetCompressedInputs()`.                                  |
| `WithInputs(ReadOnlySpan<byte>)`             | The compressed inputs bytes.                                                                                 |
| `WithInputs(IEnumerable<ConfirmedInputs<TInput>>)` | A sequence of confirmed inputs, e.g. the result of [`GetSavedInputs`](xref:Backdash.INetcodeSession%601.GetSavedInputs*). |
| `WithInputProvider(..)` / `UseInputProvider<T>()` | A custom [`IInputProvider<TInput>`](xref:Backdash.Synchronizing.Input.Confirmed.IInputProvider%601).  |

The replay must use the same input type, input serializer and endianness as the recorded session, and starts from
frame `0`, so your game must start from the same initial state.

- **Players:** the session creates the player list for you;
  [`AddPlayer`](xref:Backdash.INetcodeSession.AddPlayer*) returns `ResultCode.NotSupported` and
  [`AddLocalInput`](xref:Backdash.INetcodeSession%601.AddLocalInput*) does nothing.
- **Inputs:** [`SynchronizeInputs`](xref:Backdash.INetcodeSession%601.SynchronizeInputs*) returns
  `ResultCode.NotSynchronized` before [`Start`](xref:Backdash.INetcodeSession.Start*) and while the replay is paused,
  and `ResultCode.InputDropped` after the last recorded frame.
- **End of the replay:** [`OnReplayCompleted`](xref:Backdash.INetcodeSessionHandler.OnReplayCompleted*) is called once when
  the replay reaches the last recorded frame. If the replay is rewound and reaches the end again, it is called again.
- **State:** supports [`LoadFrame`](xref:Backdash.INetcodeSession.LoadFrame*) and
  [`LoadSnapshot`](xref:Backdash.INetcodeSession.LoadSnapshot*).

### Controlling the replay

A replay session has a [`SessionReplayControl`](xref:Backdash.Synchronizing.SessionReplayControl), available in
[`ReplayController`](xref:Backdash.INetcodeSession.ReplayController). It is `null` in every other mode.

```csharp
if (session.IsReplay())
{
    var control = session.ReplayController;

    if (keyboard.IsKeyPressed(Keys.Space))
        control.TogglePause();
    else if (keyboard.IsKeyPressed(Keys.Right))
        control.Play();
    else if (keyboard.IsKeyPressed(Keys.Left))
        control.Play(isBackwards: true);
}
```

| Member              | Description                                                                                       |
|---------------------|---------------------------------------------------------------------------------------------------|
| `IsPaused`          | `true` while the replay is paused. A paused replay doesn't advance frames.                        |
| `Pause()`           | Pauses the replay.                                                                                |
| `TogglePause()`     | Pauses or resumes the replay.                                                                     |
| `Play(bool isBackwards = false)` | Resumes the replay, forwards or backwards.                                           |
| `IsBackward`        | `true` when the replay plays backwards. Can be set directly.                                      |
| `ToggleBackwards()` | Switches between forwards and backwards.                                                          |
| `MaxBackwardFrames` | How many frames can be played backwards. Defaults to 300 frames (5 seconds at 60 fps).            |
| `LastInputFrame`    | The last recorded input frame.                                                                    |

Playing backwards loads the states saved while playing forwards, so the replay keeps at least `MaxBackwardFrames`
saved states. When there is no saved state for the previous frame, the replay is paused and set to play forwards
again.

`MaxBackwardFrames` can only be set on creation. To change it, pass your own controller in the replay options:

```csharp
using Backdash.Synchronizing;

var replay = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPlayerCount(2)
    .ForReplay(options =>
    {
        options.WithInputsFile("match.inputs");
        options.ReplayController = new SessionReplayControl
        {
            MaxBackwardFrames = FrameSpan.FromSeconds(10),
        };
    })
    .Build();
```

## Feature support by mode

| Feature                                                               | Remote | Local | Spectator | SyncTest | Replay |
|-----------------------------------------------------------------------|:------:|:-----:|:---------:|:--------:|:------:|
| Network connection                                                    | Yes    | No    | Yes (host only) | No | No     |
| Rollbacks                                                             | Yes    | No    | No        | Forced   | No     |
| Add local input                                                       | Yes    | Yes   | Ignored   | Yes      | Ignored |
| Host spectators                                                       | Yes    | No    | No        | No       | No     |
| Input listener and confirmed input history                            | Yes    | Yes   | No        | No       | No     |
| [`LoadFrame`](xref:Backdash.INetcodeSession.LoadFrame*)               | Yes    | Yes   | Yes       | Yes      | Yes    |
| [`LoadSnapshot`](xref:Backdash.INetcodeSession.LoadSnapshot*)         | Throws | Yes   | Throws    | Yes      | Yes    |
| [`ReplayController`](xref:Backdash.INetcodeSession.ReplayController)  | `null` | `null` | `null`   | `null`   | Yes    |
| Network stats ([`UpdateNetworkStats`](xref:Backdash.INetcodeSession.UpdateNetworkStats*)) | Yes | No | Yes (host) | No | No |
