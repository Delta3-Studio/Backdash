# Getting Started

## Installing

[NuGet package](https://www.nuget.org/packages/Backdash):

```ps
> dotnet add package Backdash
```

## Game State and Inputs

Your game probably has many moving parts. [Backdash](https://github.com/Delta3-Studio/Backdash) only depends on these
two:

- **Game State** describes the current state of everything in your game. In a shooter, this would include the position
  of the ship and all the enemies on the screen, the location of all the bullets, how much health each opponent has, the
  current score, etc.

- **Game Inputs** are the set of things that modify the game state. These obviously include the joystick and button
  presses done by the player, but can also include other non-obvious inputs as well. For example, if your game uses the
  current time of day to calculate something in the game, the current time of day at the beginning of a frame is also an
  input.

There are many other things in your game engine that are neither game state nor inputs. For example, your audio and
video renderers are not game state since they don't affect the outcome of the game. If you have a special
effects engine that's generating effects that do not have an impact on the game, they can be excluded from the game
state as well.

## Using State and Inputs for Synchronization

Each player in a [Backdash](https://github.com/Delta3-Studio/Backdash) networked game has a complete copy of the game
running. [Backdash](https://github.com/Delta3-Studio/Backdash) needs to keep both copies of the
game state in sync to ensure that both players are experiencing the same game. It would be much too expensive to send an
entire copy of the game state between players every frame.
Instead, [Backdash](https://github.com/Delta3-Studio/Backdash)
sends the players' inputs to each other and has
each player step the game forward. For this to work, your game engine must meet three criteria:

1. The game simulation must be fully deterministic. That is, for any given game state and inputs, advancing the game
   state by exactly 1 frame must result in identical game states for all players.
2. The game state must be fully encapsulated and serializable.
3. Your game engine must be able to load, save, and execute a single simulation frame without rendering the result of
   that frame. **This will be used to implement rollbacks**.

## Programming Guide

The following section contains a walk-through for porting your application
to [Backdash](https://github.com/Delta3-Studio/Backdash).

For a detailed description of the
[Backdash](https://github.com/Delta3-Studio/Backdash) API, please see
the [API Reference Docs](xref:Backdash).

### Interfacing with [Backdash](https://github.com/Delta3-Studio/Backdash)

[Backdash](https://github.com/Delta3-Studio/Backdash) is designed to be easy to interface with new and existing game
engines. It handles most of the implementation of handling rollbacks by calling out to your application via
the [`INetcodeSessionHandler`](xref:Backdash.INetcodeSessionHandler)
hooks.

### Creating the [`INetcodeSession`](xref:Backdash.INetcodeSession%601) Object

The [`INetcodeSession<TInput>`](xref:Backdash.INetcodeSession%601) object is
your interface to the [Backdash](https://github.com/Delta3-Studio/Backdash) framework.

Create one with the `RollbackNetcode.WithInputType` builder. The input type must be unmanaged: a flags enum or a struct
made up of unmanaged fields is a common choice (see [Serialization](serialization.md)).

For example, given user-defined types for the **Game State** and **Game Input**:

```csharp
public class MyGameState {
    public MyGameState() {
        /* initialize state */
    }

    /* members */
}

[Flags]
public enum MyGameInput {
    /* members */
}
```

To create a new session bound to port `9001`:

```csharp
using Backdash;

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .Configure(options =>
    {
        options.LocalPort = 9001;
    })
    .Build();

```

> [!TIP]
> If you want to use an integer type as your input type:
>
> `RollbackNetcode.WithInputType(t => t.Integer<uint>())`

The session builder can be used to configure the session by setting [`NetcodeOptions`](xref:Backdash.Options.NetcodeOptions):

- passing an instance to `.WithOptions(..)`
- using a delegate function on `.Configure(options => {})`
- using the fluent API

```csharp
using Backdash;

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(9001)
    .WithInputDelayFrames(2)
    .WithLogLevel(LogLevel.Warning)
    .Build();

```

See [Session Configuration](configuration.md) for every available option and its default value.

### Session handler

You should also define an implementation of
the [`INetcodeSessionHandler`](xref:Backdash.INetcodeSessionHandler)
filled in with your game's callback functions for managing game state.

```csharp
using Backdash;
using Backdash.Serialization;

public class MySessionHandler : INetcodeSessionHandler
{
    public void OnSessionStart() { /* ... */ }
    public void OnSessionClose() { /* ... */ }
    public void SaveState(Frame frame, ref readonly BinaryBufferWriter writer) { /* ... */ }
    public void LoadState(Frame frame, ref readonly BinaryBufferReader reader) { /* ... */ }
    public void AdvanceFrame() { /* ... */ }
    public void TimeSync(FrameSpan framesAhead) { /* ... */ }
    public void OnPeerEvent(NetcodePlayer player, in PeerEventInfo evt) { /* ... */ }
}
```

And then, set it into the session:

```csharp
session.SetHandler(new MySessionHandler());
```

The [`INetcodeSession`](xref:Backdash.INetcodeSession%601) object should only
be used for a single game session. If you need to connect to another opponent, you must close the existing session
object using
[`.Dispose`](https://learn.microsoft.com/en-us/dotnet/api/system.idisposable.dispose) method first, and
then start a new one:

```csharp
/* Close the current session to start a new one */
session.Dispose();
```

### Setting Players

When you created the [`INetcodeSession`](xref:Backdash.INetcodeSession%601),
you didn't specify any information about the players participating in the game.
To do so, add a [`NetcodePlayer`](xref:Backdash.NetcodePlayer) for each
player with `AddPlayer`, or provide the players to the builder with `WithPlayers`. The following example shows a
2-player remote session:

```csharp
var player1 = NetcodePlayer.CreateLocal(); // local player number 1

var player2Endpoint = IPEndPoint.Parse("192.168.0.100:8001"); // player 2 ip and port
var player2 = NetcodePlayer.CreateRemote(player2Endpoint); // remote player number 2

// add players in session builder
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(9001)
    .WithPlayers(player1, player2) // player list
    .ForRemote()
    .Build();

// ...
```

You can also add players after building the session and before starting it:

```csharp

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(9001)
    .ForRemote()
    .Build();

ResultCode result;
result = session.AddPlayer(player1);
// ...
result = session.AddPlayer(player2);
// ...
```

Every instance of [`NetcodePlayer`](xref:Backdash.NetcodePlayer) has a unique [`Id`](xref:Backdash.NetcodePlayer.Id) (a `Guid`, which can be set
when you create the player).

When a [`NetcodePlayer`](xref:Backdash.NetcodePlayer) is added to a session, it will
receive a unique [`Index`](xref:Backdash.NetcodePlayer.Index) and [`Number`](xref:Backdash.NetcodePlayer.Number).

`CustomId` is an application-defined identifier you can use to look up a player. It does not change Backdash's
session-assigned `Index` or `Number`.

```csharp
var player1 = NetcodePlayer.CreateLocal(); // local player number 1
player1.CustomId = 10;
var player2 = NetcodePlayer.CreateRemote(player2Endpoint); // remote player number 2
player2.CustomId = 20;

if (session.TryGetPlayerByCustomId(20, out var foundPlayer))
    Console.WriteLine($"Player 20 found: {foundPlayer.Id}");

// ...
```

Another useful option is to inherit the class `NetcodePlayer` and customize it as needed:

```csharp
public enum PlayerSide
{
    Left = -1,
    Right = 1,
}

public sealed class SessionPlayer : NetcodePlayer
{
    public SessionPlayer(
        int playerNumber, PlayerSide side,
        PlayerType type, IPEndPoint? endPoint = null
    ) : base(type, endPoint)
    {
        PlayerSide = side;
        CustomId = playerNumber;
    }

    public readonly PlayerSide PlayerSide;

    // ...
}

```

> For further, more complex setups, check the [samples](https://github.com/Delta3-Studio/Backdash/tree/master/samples)
> and [Session Modes](session_modes.md).

### Starting session

After setting up the players, you must call the
session [`Start`](xref:Backdash.INetcodeSession.Start*)
method. This will start all the background work, like the socket receiver, input queue, peer synchronization, etc.

```csharp
session.Start();
```

### Synchronizing Local and Remote Inputs

Input synchronization happens on
the [session](xref:Backdash.INetcodeSession%601) at the top of each game
frame.
This is done by
calling [`AddLocalInput`](xref:Backdash.INetcodeSession%601.AddLocalInput*)
for each local player
and [`SynchronizeInputs`](xref:Backdash.INetcodeSession%601.SynchronizeInputs*)
to collect the inputs for all players. Check the return value of `SynchronizeInputs`. If it is not
[`ResultCode.Ok`](xref:Backdash.ResultCode), do not advance the game state.
For a remote session, this can happen when Backdash reaches its prediction limit while waiting for remote input.

After synchronizing, read one player's value from `CurrentInputs[index]`, or copy all values into a caller-provided
buffer with `GetInputs`. `GetInput(player)` returns a `SynchronizedInput<TInput>`; its `Input` property contains the
game input and its `Disconnected` property indicates the player's connection state.

For example, if your code looks like this currently for a local game:

```csharp
MyGameInput player1Input = GetControllerInput(0);
MyGameInput player2Input = GetControllerInput(1);

/* send p1 and p2 to the game */
AdvanceGameState(player1Input, player2Input, gameState);
```

You should change it to read as follows:

```csharp

// Keep the local player's NetcodePlayer reference.
var localPlayer = player1;

var localInput = GetControllerInput(0); // read the controller

// notify Backdash of the local player's inputs
var result = session.AddLocalInput(localPlayer, localInput);

if (result is ResultCode.Ok)
{
    result = session.SynchronizeInputs();
    if (result is ResultCode.Ok)
    {
        var gameInputs = session.CurrentInputs;
        AdvanceGameState(gameInputs[0], gameInputs[1], gameState);
    }
}
```

Call [`SynchronizeInputs`](xref:Backdash.INetcodeSession%601.SynchronizeInputs*) every frame,
including during a rollback. Advance the game with synchronized inputs, not directly with newly read controller values.
During rollback, Backdash replays the inputs associated with the resimulated frames. If you configure an input delay,
newly submitted local input is applied to a later frame.

### Implementing your `save` and `load` state handlers

[Backdash](https://github.com/Delta3-Studio/Backdash) will call the [`LoadState`](xref:Backdash.INetcodeSessionHandler.LoadState*)
and [`SaveState`](xref:Backdash.INetcodeSessionHandler.SaveState*) callbacks to periodically _save_ and _restore_ the state of your game.

The [`SaveState`](xref:Backdash.INetcodeSessionHandler.SaveState*) callback receives a `BinaryBufferWriter`. Write each game-state member to it.

The [`LoadState`](xref:Backdash.INetcodeSessionHandler.LoadState*) function should restore the game state from a previously saved binary buffer using the `BinaryBufferReader`, reading
each member.

> [!IMPORTANT]
> **⚠️:** You must read and write members in the **SAME ORDER** and also ensure the same size (like arrays or lists).

For example:

```csharp
using System.Numerics;
using Backdash;
using Backdash.Serialization;
using Backdash.Serialization.Numerics;


public class MyGameState
{
    public int Value1;
    public Vector2 Value2;
}

public class MySessionHandler : INetcodeSessionHandler
{
    MyGameState currentGameState = new();

    public void SaveState(Frame frame, ref readonly BinaryBufferWriter writer)
    {
        writer.Write(in currentGameState.Value1);
        writer.Write(in currentGameState.Value2);
    }

    public void LoadState(Frame frame, ref readonly BinaryBufferReader reader)
    {
        reader.Read(ref currentGameState.Value1);
        reader.Read(ref currentGameState.Value2);

        /* or also:
        currentGameState.Value1 = reader.ReadInt32();
        currentGameState.Value2 = reader.ReadVector2();
        */
    }

    /* ... */
}
```

> [!TIP]
> To use another serializer for the state (e.g. MemoryPack), see [Serialization](serialization.md#custom-state-serializer).
> Saved states, checksums and snapshots are covered in [State Management](state_management.md).

### Advance Frame Callback

This callback is called during a rollback, once for each frame that must be re-simulated, after the
[`LoadState`](xref:Backdash.INetcodeSessionHandler.LoadState*) of the first one. Here, you must synchronize inputs and
advance the state.

Usually something like:

```csharp
// ...
public void AdvanceFrame()
{
    session.SynchronizeInputs();
    var gameInputs = session.CurrentInputs;
    AdvanceGameState(gameInputs[0], gameInputs[1], gameState);
}
// ...
```

### Remaining Callbacks

There are other callbacks in
the [`INetcodeSessionHandler`](xref:Backdash.INetcodeSessionHandler) for
connection starting/closing the session, peer events, etc.

Check the
**[API Docs for more information](xref:Backdash.INetcodeSessionHandler)**.

### Frame Lifecycle

We're almost done. The last step is to notify [Backdash](https://github.com/Delta3-Studio/Backdash) every time your frame
starts and every time the **game state** finishes advancing by one frame.

Just call the [`BeginFrame`](xref:Backdash.INetcodeSession.BeginFrame*) method in the session at the beginning of each
frame and [`AdvanceFrame`](xref:Backdash.INetcodeSession.AdvanceFrame*) after you've finished one frame **but before you've started the next**.

So, the code for each frame should be something close to:

```csharp
public void Update(){
    session.BeginFrame();

    var localInput = GetControllerInput(localPlayer.Index);
    var result = session.AddLocalInput(localPlayer, localInput);

    if (result is not ResultCode.Ok)
        return;

    result = session.SynchronizeInputs();
    if (result is not ResultCode.Ok)
        return;

    var gameInputs = session.CurrentInputs;
    AdvanceGameState(gameInputs[0], gameInputs[1], gameState);

    session.AdvanceFrame();
}
```

## Tuning Your Application: Input Delay and Prediction

[Backdash](https://github.com/Delta3-Studio/Backdash) lets you configure how many frames to delay local input. If remote
input takes longer to arrive than this delay covers, Backdash predicts the missing input and may roll back when the
actual input arrives. You can adjust the delay during a session. The right value depends on how much input latency your
game can tolerate and how disruptive visible rollbacks are.

Increasing input delay can reduce the number of predicted frames, but it also adds latency to local controls. Start with
a low delay and tune it against real network conditions and playtesting. Games with precise timing often need less input
delay than turn-based or slower-paced games.

Longer rollbacks can make corrections more noticeable. For effects that should only be presented once, separate their
presentation from deterministic simulation so rollback re-simulation does not replay sounds, particles, or other visual
effects multiple times.

See [Connection Events and Network Stats](connection_events.md) for dynamic input delay and time synchronization.

## Next Steps

- [Session Configuration](configuration.md): every session option.
- [Engine Integration](engine_integration.md): wiring the session into a real game loop.
- [Session Modes](session_modes.md): local, spectator, sync-test and replay sessions.
- [Best Practices and Troubleshooting](troubleshooting.md): keeping the simulation deterministic.
