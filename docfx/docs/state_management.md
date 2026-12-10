# State Management

Backdash saves your game state every frame so it can roll back to an earlier frame and simulate it again. This page
explains how those saved states are stored, how checksums are calculated and compared, and how you can read and load
saved states yourself.

It assumes you already implemented the [`SaveState`](xref:Backdash.INetcodeSessionHandler.SaveState*) and
[`LoadState`](xref:Backdash.INetcodeSessionHandler.LoadState*) callbacks. If not, start with
[Implementing your save and load state handlers](getting_started.md#implementing-your-save-and-load-state-handlers)
and see [Serialization](serialization.md) for the binary reader and writer.

## How states are saved

On every [`AdvanceFrame`](xref:Backdash.INetcodeSession.AdvanceFrame*), including the frames simulated again during a
rollback, the session:

1. Takes the next [`SavedState`](xref:Backdash.Synchronizing.State.SavedState) slot from the
   [`IStateStore`](xref:Backdash.Synchronizing.State.IStateStore).
2. Calls your [`SaveState`](xref:Backdash.INetcodeSessionHandler.SaveState*) callback with a `BinaryBufferWriter` that
   writes into that slot.
3. Computes the [`Checksum`](xref:Backdash.Checksum) of the written bytes with the
   [`IChecksumProvider`](xref:Backdash.Synchronizing.State.IChecksumProvider).

When a rollback is needed, the session finds the saved state of the frame to go back to and passes its bytes to your
[`LoadState`](xref:Backdash.INetcodeSessionHandler.LoadState*) callback.

The default store, [`DefaultStateStore`](xref:Backdash.Synchronizing.State.DefaultStateStore), is a ring buffer: it
allocates a fixed number of `SavedState` entries when the session is created and reuses them, overwriting the oldest
state. After the first frames, saving a state doesn't allocate memory.

### How many states are kept

The number of saved states is the largest of these two values:

- [`PredictionFrames`](xref:Backdash.Options.NetcodeOptions.PredictionFrames) +
  [`PredictionFramesOffset`](xref:Backdash.Options.NetcodeOptions.PredictionFramesOffset)
- [`SaveStateCount`](xref:Backdash.Options.NetcodeOptions.SaveStateCount)

| Option                   | Builder method                     | Default | Description                                                                 |
|--------------------------|------------------------------------|---------|-----------------------------------------------------------------------------|
| `PredictionFrames`       | `WithPredictionFrames(int)`        | `16`    | Max frames the session can predict ahead of the confirmed inputs.          |
| `PredictionFramesOffset` | `WithPredictionFramesOffset(int)`  | `2`     | Extra saved states added to `PredictionFrames`.                             |
| `SaveStateCount`         | `WithSaveStateCount(int)`          | `0`     | Overrides the number of saved states when it is greater than the sum above. |

With the defaults, the last 18 frames are kept. A rollback can never go further back than `PredictionFrames`, so the
defaults are enough for online play.

Keep more states only when you need to go back further yourself, e.g. to rewind a local session with
[`LoadFrame`](xref:Backdash.INetcodeSession.LoadFrame*). Prefer `SaveStateCount` for that, because raising
`PredictionFrames` also lets the session predict further ahead, which makes the rollbacks longer.

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithSaveStateCount(120) // keep 2 seconds of states at 60 fps
    .ForLocal()
    .Build();
```

Some session modes have their own requirements:

- **SyncTest:** [`CheckDistanceFrames`](xref:Backdash.Options.SyncTestOptions%601.CheckDistanceFrames) must be lower
  than the number of saved states, or the builder throws an `ArgumentOutOfRangeException`. Increase
  `SaveStateCount` for a larger check distance.
- **Replay:** keeps at least
  [`MaxBackwardFrames`](xref:Backdash.Synchronizing.SessionReplayControl.MaxBackwardFrames) states (300 by default),
  so it can play backwards. See [Session Modes](session_modes.md#replay).

### State size hint

Each saved state has its own buffer, pre-allocated with
[`StateSizeHint`](xref:Backdash.Options.NetcodeOptions.StateSizeHint) bytes (`512` by default). The buffer grows when
your state is bigger, but setting the hint close to your real state size avoids those reallocations in the first
frames:

```csharp
using Backdash.Data;

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithStateSizeHint(ByteSize.FromKibiBytes(4)) // or .WithStateSizeHint(4096)
    .Build();
```

The builder method never sets the hint below 8 bytes. To find your state size, read
[`CurrentStateSize`](xref:Backdash.INetcodeSessionInfo.CurrentStateSize) on a running session.

### Custom state store

You can replace the state store by implementing
[`IStateStore`](xref:Backdash.Synchronizing.State.IStateStore) and registering it with
[`WithStateStore`](xref:Backdash.NetcodeSessionBuilder%601.WithStateStore*):

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithStateStore(new MyStateStore())
    .Build();
```

The session calls `Initialize` once with the number of states to keep, writes each new state into the entry returned by
`Next()` and then calls `Advance()`. `Last()` must return the most recently advanced entry. To roll back, it calls
`TryLoad(frame, ...)`, which must also move the store position so the next saved state comes right after the loaded
one. `TryGet` and `Get` read a state without moving the position, `Seek` only moves the position and `Clear` discards
all states. Use [`DefaultStateStore`](xref:Backdash.Synchronizing.State.DefaultStateStore) as a reference.

## Reading saved states

[`INetcodeSessionInfo`](xref:Backdash.INetcodeSessionInfo) gives read access to the saved states in every session mode:

| Member                                                                         | Description                                                 |
|--------------------------------------------------------------------------------|-------------------------------------------------------------|
| [`GetSavedState()`](xref:Backdash.INetcodeSessionInfo.GetSavedState*)           | The last saved state.                                       |
| [`GetSavedState(Frame)`](xref:Backdash.INetcodeSessionInfo.GetSavedState*)      | The saved state of a frame, or `null` if it isn't stored.  |
| [`CurrentChecksum`](xref:Backdash.INetcodeSessionInfo.CurrentChecksum)          | The checksum of the last saved state.                       |
| [`CurrentStateSize`](xref:Backdash.INetcodeSessionInfo.CurrentStateSize)        | The size of the last saved state.                           |
| [`GetStateSnapshot()`](xref:Backdash.INetcodeSessionInfo.GetStateSnapshot*)     | A copy of the last saved state.                             |
| [`GetStateSnapshot(Frame)`](xref:Backdash.INetcodeSessionInfo.GetStateSnapshot*) | A copy of the saved state of a frame, or `null`.           |

A [`SavedState`](xref:Backdash.Synchronizing.State.SavedState) has the `Frame`, the `Checksum`, the `Size` and the
serialized bytes in `GameState`.

> [!WARNING]
> A `SavedState` is an entry of the store, and its buffer is reused for a later frame. Don't keep a reference to it:
> call `ToSnapshot()` (or use `GetStateSnapshot`) to get a copy.

Showing the checksum on screen is a simple way to check that two peers are in sync:

```csharp
debugText = $"Frame {session.CurrentFrame.Number} #{session.CurrentChecksum}";
```

## Checksums

The checksum of each saved state is used to compare states without comparing their bytes: by
[SyncTest sessions](troubleshooting.md#use-synctest-to-find-desynchronization) to detect a desync after a rollback, and
by the [network consistency checks](#network-consistency-checks) to compare states between peers.

The default provider is [`Fletcher32ChecksumProvider`](xref:Backdash.Synchronizing.State.Fletcher32ChecksumProvider),
an implementation of the [Fletcher-32](https://en.wikipedia.org/wiki/Fletcher%27s_checksum) algorithm.

To use another algorithm, implement [`IChecksumProvider`](xref:Backdash.Synchronizing.State.IChecksumProvider):

```csharp
using Backdash;
using Backdash.Synchronizing.State;

public sealed class Fnv1AChecksumProvider : IChecksumProvider
{
    public Checksum Compute(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return Checksum.Empty;

        var hash = 2166136261u;
        foreach (var value in data)
            hash = (hash ^ value) * 16777619u;

        return new Checksum(hash);
    }
}
```

And register it with
[`WithChecksumProvider`](xref:Backdash.NetcodeSessionBuilder%601.WithChecksumProvider*). There is also an overload
that takes a [`ChecksumDelegate`](xref:Backdash.Synchronizing.State.ChecksumDelegate), a function that receives the
state bytes and returns a `uint`:

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithChecksumProvider(new Fnv1AChecksumProvider())
    // or .WithChecksumProvider<Fnv1AChecksumProvider>()
    // or .WithChecksumProvider(data => MyHash(data))
    .Build();
```

All peers must use the same provider, and it must be deterministic: the same bytes must always give the same value.

> [!NOTE]
> A checksum of `0` ([`Checksum.Empty`](xref:Backdash.Checksum.Empty)) means "no checksum" for the consistency
> checks, so frames with an empty checksum are never compared.
> [`EmptyChecksumProvider`](xref:Backdash.Synchronizing.State.EmptyChecksumProvider) always returns it, which turns
> the checksum calculation off.

## State serialization endianness

[`StateSerializationEndianness`](xref:Backdash.Options.NetcodeOptions.StateSerializationEndianness) sets the byte order
used by the `BinaryBufferWriter` and `BinaryBufferReader` passed to `SaveState` and `LoadState`. It defaults to
`LittleEndian`. When set to `null`, the session uses the network endianness,
[`NetworkSerializationEndianness`](xref:Backdash.Options.ProtocolOptions.NetworkSerializationEndianness)
(`BigEndian` by default).

```csharp
using Backdash.Network;

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithStateSerializationEndianness(Endianness.LittleEndian)
    .Build();
```

The saved state never leaves the machine, but its checksum does. Using the same endianness on every peer makes the
state bytes, and so the checksums, the same on machines with a different native byte order. It also matters if you
store [snapshots](#loading-frames-and-snapshots) to load them on another machine. The endianness in use is available
in [`INetcodeSessionInfo.StateSerializationEndianness`](xref:Backdash.INetcodeSessionInfo.StateSerializationEndianness).

## Loading frames and snapshots

Besides the automatic rollbacks, you can load a state yourself, e.g. for a training mode that resets a combo, or to
rewind a local match. Both ways below call your [`LoadState`](xref:Backdash.INetcodeSessionHandler.LoadState*)
callback and set [`CurrentFrame`](xref:Backdash.INetcodeSessionInfo.CurrentFrame) to the loaded frame.

### LoadFrame

[`LoadFrame`](xref:Backdash.INetcodeSession.LoadFrame*) loads a frame that is still in the state store. It returns
`false` when the frame isn't stored anymore (see [How many states are kept](#how-many-states-are-kept)), and `true`
without loading anything when the frame is the current one.

```csharp
// rewind 5 frames
if (!session.LoadFrame(session.CurrentFrame - 5))
    session.WriteLog("Frame not found");
```

How each session mode handles it:

- **Local:** discards the inputs after the loaded frame, so the frames are simulated again with new inputs. The
  confirmed input history is also cut at the loaded frame. Passing `Frame.Null` resets the session to frame `0`
  (and clears the saved states and the input history).
- **Replay:** used to play backwards. When the frame isn't stored, the replay is paused.
- **Spectator:** loads the stored frame.
- **Remote and SyncTest:** load the frame with the same code that runs the rollbacks.

> [!WARNING]
> In a `Remote` session, loading a frame yourself is not synchronized with the other peers. Use it only in offline
> sessions.

### Snapshots

A [`StateSnapshot`](xref:Backdash.Synchronizing.State.StateSnapshot) is a copy of a saved state that doesn't depend on
the state store: it has the `Frame`, the `Checksum` and the `State` bytes, and stays valid for as long as you keep it.
Get one with [`GetStateSnapshot`](xref:Backdash.INetcodeSessionInfo.GetStateSnapshot*) and load it later with
[`LoadSnapshot`](xref:Backdash.INetcodeSession.LoadSnapshot*):

```csharp
using Backdash.Synchronizing.State;

StateSnapshot? snapshot = null;

void HandleDebugKeys()
{
    if (keyboard.IsKeyPressed(Keys.C))
        snapshot = session.GetStateSnapshot();
    else if (keyboard.IsKeyPressed(Keys.V) && snapshot is not null)
        session.LoadSnapshot(snapshot);
}
```

Because the snapshot holds only bytes, you can also store it and create it again later:

```csharp
File.WriteAllBytes("snapshot.bin", snapshot.State);

// ...

var bytes = File.ReadAllBytes("snapshot.bin");
var loaded = new StateSnapshot(snapshot.Frame, snapshot.Checksum, bytes);
```

`LoadSnapshot` is supported by `Local`, `SyncTest` and `Replay` sessions. `Remote` and `Spectator` sessions throw an
`InvalidOperationException`, as loading an arbitrary state would break the synchronization with the other peers.

- **Local:** the saved states are cleared and the snapshot becomes the only saved state. A snapshot from a frame after
  the current one is loaded as the previous frame.
- **SyncTest:** the pending frame verifications are discarded. A snapshot with no state bytes is ignored.
- **Replay:** the replay continues from the snapshot frame. The state store is not changed.

## Viewing the state

The saved state is just bytes. To turn it back into something readable, implement the optional
[`CreateState`](xref:Backdash.INetcodeSessionHandler.CreateState*) callback in your session handler. It receives the
reader of a saved state and returns an object with its values:

```csharp
using Backdash;
using Backdash.Serialization;

public class MyGameState
{
    public int Score;
    public int Health;
}

public class MySessionHandler : INetcodeSessionHandler
{
    MyGameState currentGameState = new();

    public void SaveState(Frame frame, ref readonly BinaryBufferWriter writer)
    {
        writer.Write(in currentGameState.Score);
        writer.Write(in currentGameState.Health);
    }

    public void LoadState(Frame frame, ref readonly BinaryBufferReader reader)
    {
        currentGameState.Score = reader.ReadInt32();
        currentGameState.Health = reader.ReadInt32();
    }

    public object? CreateState(Frame frame, ref readonly BinaryBufferReader reader) =>
        new MyGameState
        {
            Score = reader.ReadInt32(),
            Health = reader.ReadInt32(),
        };

    /* ... */
}
```

The default implementation returns `null`. `CreateState` is used by:

- **SyncTest sessions**, to log and compare both states when a desync is found. See
  [Use SyncTest to Find Desynchronization](troubleshooting.md#use-synctest-to-find-desynchronization).
- **The state viewing extensions** in [`NetcodeSessionExtensions`](xref:Backdash.NetcodeSessionExtensions):

| Method                                         | Description                                                                 |
|------------------------------------------------|-----------------------------------------------------------------------------|
| `GetStateString(IStateStringParser? parser = null)` | The text representation of the last saved state.                        |
| `GetStateString(StateSnapshot, IStateStringParser? parser = null)` | The text representation of a snapshot.                      |
| `EnumerateSnapshots(Frame? frame = null)`       | All stored states as snapshots, from the newest (or from `frame`) to the oldest. |
| `EnumerateStateStrings(Frame? frame = null, IStateStringParser? parser = null)` | The text representation of all stored states, newest first. |

The text methods return a [`StatePreview`](xref:Backdash.Synchronizing.State.StatePreview) with the `Frame`, the
`Checksum` and the `State` text:

```csharp
foreach (var preview in session.EnumerateStateStrings().Take(3))
{
    Console.WriteLine($"--> State(Frame: {preview.Frame.Number}, Checksum: {preview.Checksum})");
    Console.WriteLine(preview.State);
}
```

The text is created by an [`IStateStringParser`](xref:Backdash.Synchronizing.State.IStateStringParser) from the object
returned by `CreateState`. When no parser is given, `IStateStringParser.Default` is used: it formats the object as JSON
when the runtime supports dynamic code, and uses the object's `ToString()` otherwise (e.g. with Native AOT). For AOT,
pass a [`JsonTypeInfoStateStringParser`](xref:Backdash.Synchronizing.State.JsonTypeInfoStateStringParser) created from
a source generated `JsonTypeInfo`.

## Network consistency checks

Rollbacks only fix wrong input predictions. If the simulation itself isn't deterministic, two peers can drift apart
while receiving the same inputs. `Remote` sessions detect it by comparing state checksums with each peer:

1. Every [`ConsistencyCheckInterval`](xref:Backdash.Options.ProtocolOptions.ConsistencyCheckInterval), a peer picks a
   frame [`ConsistencyCheckDistance`](xref:Backdash.Options.ProtocolOptions.ConsistencyCheckDistance) frames before the
   last input received from the other peer, and asks for its checksum. Only frames confirmed by all players are
   compared, as only those can't change with a rollback.
2. The other peer replies with its checksum of that frame.
3. If the checksums are different, both peers are notified with a
   [`PeerEvent.ChecksumMismatch`](xref:Backdash.PeerEvent) event.

The checksums of the last frames are kept in a separate buffer, so they are available after the states are gone from
the state store. Its size is the largest of the number of saved states and
[`ConsistencyCheckStoreSize`](xref:Backdash.Options.ProtocolOptions.ConsistencyCheckStoreSize), plus
`ConsistencyCheckDistance`.

| Option                      | Default    | Description                                                                                  |
|-----------------------------|------------|----------------------------------------------------------------------------------------------|
| `ConsistencyCheckEnabled`   | `true`     | Enables the consistency checks.                                                              |
| `ConsistencyCheckInterval`  | 1 second   | Time between checks. `TimeSpan.Zero` disables them.                                          |
| `ConsistencyCheckDistance`  | `8`        | How many frames before the last received input the checked frame is.                        |
| `ConsistencyCheckStoreSize` | `250`      | Minimum number of frame checksums kept for the checks.                                       |
| `ConsistencyCheckTimeout`   | 10 seconds | Max time without a successful check before the peer is disconnected. `TimeSpan.Zero` disables it. |

These options are in [`ProtocolOptions`](xref:Backdash.Options.ProtocolOptions). The builder has shortcuts for the
most common ones:

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithConsistencyCheck(true)
    .WithConsistencyCheckInterval(TimeSpan.FromSeconds(2))
    .ConfigureProtocol(protocol =>
    {
        protocol.ConsistencyCheckDistance = 16;
        protocol.ConsistencyCheckTimeout = TimeSpan.FromSeconds(20);
    })
    .ForRemote()
    .Build();
```

A peer keeps asking for the same frame until it gets an answer, and only picks a newer frame when the asked one may be
gone from the other peer's checksum buffer. When no check succeeds for `ConsistencyCheckTimeout`, the peer is
disconnected.

### When the checksums don't match

On a mismatch, [`OnPeerEvent`](xref:Backdash.INetcodeSessionHandler.OnPeerEvent*) is called with a
[`PeerEvent.ChecksumMismatch`](xref:Backdash.PeerEvent) event. Its
[`ChecksumMismatch`](xref:Backdash.PeerEventInfo.ChecksumMismatch) property is a
[`ChecksumMismatchEventInfo`](xref:Backdash.ChecksumMismatchEventInfo) with the `MismatchFrame`, the `LocalChecksum`
and the `RemoteChecksum`.

```csharp
public void OnPeerEvent(NetcodePlayer player, in PeerEventInfo evt)
{
    if (evt.Type is PeerEvent.ChecksumMismatch)
    {
        var info = evt.ChecksumMismatch;
        Console.WriteLine(
            $"Desync with {player} on frame {info.MismatchFrame.Number}: " +
            $"local #{info.LocalChecksum} != remote #{info.RemoteChecksum}");
    }
}
```

What happens after the event depends on the connection:

- **With a player:** the game can't continue, so the session is closed and
  [`OnSessionClose`](xref:Backdash.INetcodeSessionHandler.OnSessionClose*) is called.
- **With a spectator (on the host):** only that spectator is disconnected; the match goes on.
- **In a spectator session:** the spectator session is closed.

> [!TIP]
> A mismatch in an online match is hard to debug. Run your game in a
> [SyncTest session](troubleshooting.md#use-synctest-to-find-desynchronization) during development, which finds most
> desync causes locally, and log the saved states with [`CreateState`](#viewing-the-state).
