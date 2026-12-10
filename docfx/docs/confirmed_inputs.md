# Confirmed Inputs and Replays

A frame's inputs are **confirmed** once the session has the real input of every player for that frame, so a rollback
can no longer change them. Saving the confirmed inputs of a session is enough to replay it later, because the game
simulation is deterministic.

## Saving the input history

Enable the in-memory history with
[`SaveConfirmedInputHistory`](xref:Backdash.Options.NetcodeOptions.SaveConfirmedInputHistory) or the builder:

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithConfirmedInputHistory() // or .WithConfirmedInputHistory(initialCapacity: 18_000)
    .ForRemote()
    .Build();
```

`ConfirmedInputHistoryCapacity` sets how many frames are pre-allocated (defaults to `3600`, one minute at 60 fps). The
list still grows past it.

> [!NOTE]
> The input history is only supported by **remote** and **local** sessions.

Read the saved inputs with [`GetSavedInputs()`](xref:Backdash.INetcodeSession%601.GetSavedInputs*). It returns `null` when the history is disabled:

```csharp
if (session.GetSavedInputs() is { } savedInputs)
{
    Console.WriteLine($"Confirmed frames: {savedInputs.Count}");

    // all inputs serialized and compressed with Deflate
    byte[] replayBytes = savedInputs.GetCompressedInputs();
    File.WriteAllBytes("match.inputs", replayBytes);
}
```

The history keeps every confirmed frame since the session started. Call `savedInputs.Clear()` to discard it when only
recent inputs matter, so it does not grow for the whole session. A cleared history no longer starts at frame `0`, so
it can only be replayed from a game state that matches the frame where it restarts.

> [!WARNING]
> The history is updated by the session during `BeginFrame`/`AdvanceFrame`. Read it from the game loop thread, or copy
> it first, as it is not thread-safe.

## Replaying a session

A replay session simulates the saved inputs, starting from frame `0`:

```csharp
var replay = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPlayerCount(2) // same number of players of the recorded session
    .ForReplay(options => options.WithInputsFile("match.inputs"))
    .Build();
```

Use the same input type, input serializer and endianness that recorded the inputs. The replay can be controlled with
`session.ReplayController`, e.g. to pause or to play backwards. See [Session Modes](session_modes.md) for the replay
session and its controls.

## Custom input listener

To handle confirmed inputs yourself (e.g. streaming them to a file or server), implement
[`IInputListener<TInput>`](xref:Backdash.Synchronizing.Input.Confirmed.IInputListener%601)
and set it with `WithInputListener`:

```csharp
using Backdash;
using Backdash.Synchronizing.Input.Confirmed;

public sealed class MyInputListener : IInputListener<MyGameInput>
{
    public void OnSessionStart(InputContext<MyGameInput> context) { /* ... */ }

    public void OnConfirmed(in Frame frame, in ConfirmedInputs<MyGameInput> inputs)
    {
        // inputs.Inputs[..inputs.Count] holds one input per player
    }

    public void OnSessionClose() { /* ... */ }
    public void Dispose() { /* ... */ }
}

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithInputListener(new MyInputListener())
    .ForRemote()
    .Build();
```

The listener works together with the input history: both receive every confirmed frame. Be aware of how each session
type calls it:

- **Remote:** frames are sent in order, only once they are confirmed by all peers. A disconnected player's input is
  `default` from the frame of the disconnection on, the same value seen by the game simulation.
- **Local:** every frame is sent on `AdvanceFrame`. After a `LoadFrame`, the frames from the loaded one onwards are
  simulated and sent again.

