# Engine Integration

This page shows how to wire a Backdash session into a real game loop. It is based on the samples in the repository:

- [`samples/SpaceWar`](https://github.com/Delta3-Studio/Backdash/tree/master/samples/SpaceWar): a MonoGame game
  (`Game1.cs`) whose netcode logic lives in
  [`samples/SpaceWar.Shared`](https://github.com/Delta3-Studio/Backdash/tree/master/samples/SpaceWar.Shared)
  (`GameSession.cs`, `Logic/*`).
- [`samples/ConsoleGame`](https://github.com/Delta3-Studio/Backdash/tree/master/samples/ConsoleGame): a console game
  driven by a timer.

It assumes you already know how to create a session, define an input type and implement
[`INetcodeSessionHandler`](xref:Backdash.INetcodeSessionHandler). If not, start with
[Getting Started](getting_started.md).

## The frame at a glance

A Backdash game advances its simulation in fixed steps. On every tick of your game loop:

1. Call [`BeginFrame`](xref:Backdash.INetcodeSession.BeginFrame*). This must happen on **every** tick, even when the
   simulation will not advance (while connecting, while waiting for a time sync, etc.).
2. Read the local controller and call [`AddLocalInput`](xref:Backdash.INetcodeSession%601.AddLocalInput*) for each
   local player.
3. Call [`SynchronizeInputs`](xref:Backdash.INetcodeSession%601.SynchronizeInputs*) to get the inputs of all players
   for the current frame.
4. Advance the game state by exactly one frame using the synchronized inputs
   ([`CurrentInputs`](xref:Backdash.INetcodeSession%601.CurrentInputs) or
   [`CurrentSynchronizedInputs`](xref:Backdash.INetcodeSession%601.CurrentSynchronizedInputs)).
5. Call [`AdvanceFrame`](xref:Backdash.INetcodeSession.AdvanceFrame*) on the session.

If step 2 or 3 does not return [`ResultCode.Ok`](xref:Backdash.ResultCode), skip steps 4 and 5 for this tick.

Rendering is separate: draw the current game state every frame, whether or not the simulation advanced.

When a rollback is needed, Backdash calls your handler's
[`LoadState`](xref:Backdash.INetcodeSessionHandler.LoadState*) and then
[`INetcodeSessionHandler.AdvanceFrame`](xref:Backdash.INetcodeSessionHandler.AdvanceFrame*) once per frame to
re-simulate. In that callback you repeat steps 3 to 5, **without** adding local input:

```csharp
public void AdvanceFrame()
{
    session.SynchronizeInputs();
    gameState.Update(session.CurrentInputs);
    session.AdvanceFrame();
}
```

### Where the callbacks run

The handler callbacks are invoked from the session methods that your game loop calls, on the same thread. For a remote
session, most of them come from `BeginFrame`: peer events
([`OnPeerEvent`](xref:Backdash.INetcodeSessionHandler.OnPeerEvent*)),
[`OnSessionStart`](xref:Backdash.INetcodeSessionHandler.OnSessionStart*),
[`TimeSync`](xref:Backdash.INetcodeSessionHandler.TimeSync*) and the rollback itself (`LoadState` followed by the
re-simulated `AdvanceFrame` calls). [`SaveState`](xref:Backdash.INetcodeSessionHandler.SaveState*) is called when you
call the session `AdvanceFrame`, to save the state of the frame that just finished.

This means you never need locks around your game state for the handler: when your `Update` calls `BeginFrame`, any
rollback is completed before `BeginFrame` returns.

## Fixed timestep

The simulation must advance by a fixed amount of time per frame. Do not pass a variable delta time into your game
logic: every peer must compute exactly the same result for the same inputs. In SpaceWar,
`GameState.Update(ReadOnlySpan<SynchronizedInput<PlayerInputs>> inputs)` receives only the inputs.

Run your loop at the same rate as the session frame rate
([`TargetFrameRate`](xref:Backdash.INetcodeSessionInfo.TargetFrameRate), set with
[`WithFrameRate`](xref:Backdash.NetcodeSessionBuilder%601.WithFrameRate*), defaults to `60`):

- **MonoGame**: SpaceWar relies on the MonoGame defaults (`IsFixedTimeStep = true` and a target of 60 updates per
  second), so `Game.Update` is the fixed tick.
- **Console**: ConsoleGame uses a `PeriodicTimer` with a period of
  [`FrameTime.ToDuration(1, 60)`](xref:Backdash.FrameTime.ToDuration*) and calls `Update` on every tick.
- **Godot**: use `_PhysicsProcess` with a fixed physics tick rate equal to the session frame rate. See
  [Godot](#godot) below.

## Sharing the simulation code

The main loop and the handler's `AdvanceFrame` must run **the same** simulation code, otherwise a re-simulated frame
will not match the frame that was predicted. Put the step in one method and call it from both places.

In SpaceWar, `GameSession` is both the object called by the game loop and the session handler. Both paths call
`gameState.Update(session.CurrentSynchronizedInputs)` followed by `session.AdvanceFrame()`:

```csharp
// main loop (simplified from SpaceWar.Shared/GameSession.cs)
public void Update(TimeSpan deltaTime)
{
    session.BeginFrame();

    // ... time sync handling, see below

    var localInput = Inputs.ReadInputs(Keyboard.GetState());

    if (nonGameState.LocalPlayer is { } localPlayer
        && session.AddLocalInput(localPlayer, localInput) is not ResultCode.Ok)
        return;

    if (session.SynchronizeInputs() is not ResultCode.Ok)
        return;

    gameState.Update(session.CurrentSynchronizedInputs);
    session.AdvanceFrame();
}

// rollback (INetcodeSessionHandler.AdvanceFrame)
public void AdvanceFrame()
{
    session.SynchronizeInputs();
    gameState.Update(session.CurrentSynchronizedInputs);
    session.AdvanceFrame();
}
```

If you use the deterministic random generator ([`Random`](xref:Backdash.INetcodeSession%601.Random)) or
[`SetRandomSeed`](xref:Backdash.INetcodeSession%601.SetRandomSeed*), do it identically in both paths. ConsoleGame calls
`session.SetRandomSeed(currentState.RandomSeed)` before `SynchronizeInputs()` in both its `UpdateState` method and its
`AdvanceFrame` callback.

> [!WARNING]
> Do not call `AddLocalInput` from the handler's `AdvanceFrame`. During a rollback it returns
> [`ResultCode.InRollback`](xref:Backdash.ResultCode). Local input is added only once per tick, by the main loop.

## Handling result codes

[`AddLocalInput`](xref:Backdash.INetcodeSession%601.AddLocalInput*) and
[`SynchronizeInputs`](xref:Backdash.INetcodeSession%601.SynchronizeInputs*) return a
[`ResultCode`](xref:Backdash.ResultCode). Both samples handle any value other than `Ok` the same way: they return from
the update without simulating and without calling `AdvanceFrame`, and try again on the next tick. The rendering of the
current state continues as usual.

The values you will usually see in a game loop:

| Result code             | Meaning                                                                                                                                           | What to do                                                                                                                             |
|-------------------------|---------------------------------------------------------------------------------------------------------------------------------------------------|----------------------------------------------------------------------------------------------------------------------------------------|
| `NotSynchronized`       | The session is still synchronizing with the peers (before [`OnSessionStart`](xref:Backdash.INetcodeSessionHandler.OnSessionStart*)).              | Skip the simulation, keep calling `BeginFrame` every tick. Show a "connecting" screen, as SpaceWar does using the peer events.          |
| `PredictionThreshold`   | This peer is too many frames ahead of the last confirmed remote input (see [`PredictionFrames`](xref:Backdash.Options.NetcodeOptions.PredictionFrames)). | Skip the frame. The game pauses until remote inputs arrive. This is normal with lag spikes; frequent occurrences point to a bad connection. |
| `InRollback`            | `AddLocalInput` was called during a rollback.                                                                                                      | A bug in your loop: only add local input from the main loop.                                                                           |
| `InputDropped`          | The local input was accepted, but it could not be queued for sending to at least one peer.                                                       | Log it. The sending queue size is `MaxPendingInputs` in the protocol options, see [Configuration](configuration.md).                  |
| `InvalidNetcodePlayer`, `PlayerOutOfRange` | The player passed to `AddLocalInput` is not a local player of this session.                                                    | A bug: pass the [`NetcodePlayer`](xref:Backdash.NetcodePlayer) instance that you added to the session.                                 |

ConsoleGame shows the last error code on screen; SpaceWar keeps the logging line commented out. Logging non-`Ok` results
at a debug level is useful while integrating.

## Time synchronization

When the session detects that this peer runs ahead of the others, it calls
[`TimeSync(FrameSpan framesAhead)`](xref:Backdash.INetcodeSessionHandler.TimeSync*) on the handler. The game should
slow down by roughly that many frames so the peers stay in step. The two samples show two ways to do it:

- **Skip ticks (SpaceWar).** The handler only stores how long to wait. The main loop keeps calling `BeginFrame`, but
  skips input and simulation until the wait is consumed:

  ```csharp
  public void TimeSync(FrameSpan framesAhead) =>
      nonGameState.SleepTime = framesAhead.Duration();

  public void Update(TimeSpan deltaTime)
  {
      session.BeginFrame();

      if (nonGameState.Sleeping) // SleepTime > TimeSpan.Zero
      {
          nonGameState.SleepTime -= deltaTime;
          return;
      }

      // ... add input, synchronize, simulate
  }
  ```

- **Block (ConsoleGame).** The handler sleeps the game thread:

  ```csharp
  public void TimeSync(FrameSpan framesAhead) => Thread.Sleep(framesAhead.Duration());
  ```

  This is simpler, but it freezes the whole loop (including rendering) for the duration.

Skipping ticks is the better fit for engines with a render loop, because the game keeps drawing and the session keeps
processing network messages in `BeginFrame` during the wait.

> [!NOTE]
> [`FrameSpan.Duration()`](xref:Backdash.FrameSpan.Duration*) without arguments uses the global
> [`FrameTime.CurrentFrameRate`](xref:Backdash.FrameTime.CurrentFrameRate) (60 by default), not the session frame
> rate. If your session uses another frame rate, use `framesAhead.Duration(session.TargetFrameRate)`.

## Separating simulation from presentation

Everything that runs inside the simulation step can run several times for the same frame: once when predicted, and
again in each rollback that re-simulates it. Keep the simulation free of side effects that the player can perceive:

- **Game state** is what you save in `SaveState`, restore in `LoadState` and advance in the simulation step. In
  SpaceWar this is `GameState` (ships, bullets, scores).
- **Non-game state** is everything else: connection status, UI text, background animation, the local player handle.
  SpaceWar keeps it in `NonGameState`, which is never saved or loaded.
- **Rendering** reads the game state and never changes it. SpaceWar's `Renderer.Draw(GameState, NonGameState)` runs
  from `Game.Draw`, after the frame has been fully resolved, so a rollback never causes a sprite to be drawn twice.

Sounds, particles, camera shakes and rumble need more care, because they are usually triggered by events that happen
inside the simulation (a hit, an explosion). The samples have no audio, so here are the general options:

- **Derive effects from the state when presenting.** Compare the current state with what was last presented (e.g. "this
  ship's health went down since the last drawn frame") and trigger the effect from `Draw`/the presentation code.
- **Skip effects during rollback.** Check [`IsInRollback`](xref:Backdash.INetcodeSessionInfo.IsInRollback) when the
  simulation wants to emit an effect:

  ```csharp
  void OnShipHit(Ship ship)
  {
      ship.Health -= 10; // game state: always applied

      if (!session.IsInRollback) // presentation: only for frames simulated by the main loop
          effects.PlayHitSound(ship.Position);
  }
  ```

  The trade-off: an event that only exists in the corrected timeline (for example, a hit that was mispredicted as a
  miss) happens during the re-simulation, so its effect is skipped.

- The handler also has optional [`BeginRollback`](xref:Backdash.INetcodeSessionHandler.BeginRollback*) and
  [`EndRollback`](xref:Backdash.INetcodeSessionHandler.EndRollback*) notifications that you can implement to, for
  example, mute an effects queue during the re-simulation and reconcile it afterwards.

See [State Management](state_management.md) for what belongs in the saved state.

## Threading

Treat the session as owned by your game loop thread: create it, call `Start`, call every per-frame method and dispose it
from that thread. The handler callbacks run on that thread as well (see [Where the callbacks run](#where-the-callbacks-run)).

The network I/O and other background work of the session is started by
[`Start`](xref:Backdash.INetcodeSession.Start*). By default it runs on separate threads
([`UseBackgroundThreads`](xref:Backdash.Options.NetcodeOptions.UseBackgroundThreads) is `true`, also set with
[`WithBackgroundThreads`](xref:Backdash.NetcodeSessionBuilder%601.WithBackgroundThreads*)). Messages received in the
background are queued and only applied to the session when your thread calls `BeginFrame`, so you do not need to
synchronize anything yourself.

Keep the default unless your platform does not allow it; with `false`, `Start` does not move the background work to a
separate thread.

## Session lifetime

- Set the handler ([`SetHandler`](xref:Backdash.INetcodeSession.SetHandler*), or `WithHandler` on the builder)
  **before** calling [`Start`](xref:Backdash.INetcodeSession.Start*).
- A session is used for a single match. To play again or against someone else, dispose it and build a new one.
- Dispose the session when the match ends or the game exits. Disposing closes the connections and calls
  [`OnSessionClose`](xref:Backdash.INetcodeSessionHandler.OnSessionClose*) on the handler.
    - SpaceWar disposes it in `Game1.Dispose(bool)`, and `SpaceWar.Lobby` in the `Dispose` of the scene that owns the
      match.
    - ConsoleGame calls `session.Dispose()` and then `await session.WaitUntilFinish()` to wait for the background work
      to stop. [`INetcodeSession`](xref:Backdash.INetcodeSession) is also `IAsyncDisposable`, and `DisposeAsync`
      does both.

## MonoGame skeleton

This skeleton has the same structure as SpaceWar (`Game1` + `GameSession`), reduced to the parts that matter for the
netcode. `MyGameInput` is your input type and `MyGameState` your deterministic game state; see
[Getting Started](getting_started.md) and [Serialization](serialization.md).

```csharp
using Backdash;
using Backdash.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

[Flags]
public enum MyGameInput : byte
{
    None = 0,
    Left = 1 << 0,
    Right = 1 << 1,
    Fire = 1 << 2,
}

public sealed class MyGameState
{
    public int Score;

    public void Update(ReadOnlySpan<MyGameInput> inputs)
    {
        // deterministic step: no delta time, no DateTime.Now, no System.Random
    }

    public void Save(ref readonly BinaryBufferWriter writer) => writer.Write(in Score);
    public void Load(ref readonly BinaryBufferReader reader) => reader.Read(ref Score);
}

// Owns the per-frame logic and is also the session handler
public sealed class Match(INetcodeSession<MyGameInput> session) : INetcodeSessionHandler
{
    readonly MyGameState gameState = new();
    readonly NetcodePlayer? localPlayer = session.GetLocalPlayer(); // null for spectators
    TimeSpan sleepTime;

    public void Update(TimeSpan elapsed)
    {
        session.BeginFrame();

        if (sleepTime > TimeSpan.Zero)
        {
            sleepTime -= elapsed;
            return;
        }

        if (localPlayer is not null
            && session.AddLocalInput(localPlayer, ReadInput(Keyboard.GetState())) is not ResultCode.Ok)
            return;

        if (session.SynchronizeInputs() is not ResultCode.Ok)
            return;

        Step();
    }

    // shared by the main loop and the rollback
    void Step()
    {
        gameState.Update(session.CurrentInputs);
        session.AdvanceFrame();
    }

    public void Draw(SpriteBatch spriteBatch)
    {
        // read gameState and draw it; never modify it here
    }

    static MyGameInput ReadInput(KeyboardState keyboard)
    {
        var input = MyGameInput.None;
        if (keyboard.IsKeyDown(Keys.Left)) input |= MyGameInput.Left;
        if (keyboard.IsKeyDown(Keys.Right)) input |= MyGameInput.Right;
        if (keyboard.IsKeyDown(Keys.LeftControl)) input |= MyGameInput.Fire;
        return input;
    }

    // INetcodeSessionHandler
    public void AdvanceFrame()
    {
        session.SynchronizeInputs();
        Step();
    }

    public void SaveState(Frame frame, ref readonly BinaryBufferWriter writer) => gameState.Save(in writer);
    public void LoadState(Frame frame, ref readonly BinaryBufferReader reader) => gameState.Load(in reader);

    public void TimeSync(FrameSpan framesAhead) =>
        sleepTime = framesAhead.Duration(session.TargetFrameRate);

    public void OnSessionStart() { /* hide the "connecting" screen */ }
    public void OnSessionClose() { /* show "disconnected" */ }
    public void OnPeerEvent(NetcodePlayer player, in PeerEventInfo evt) { /* update connection UI */ }
}

public sealed class MyGame : Game
{
    readonly GraphicsDeviceManager graphics;
    readonly INetcodeSession<MyGameInput> session;
    SpriteBatch spriteBatch = null!;
    Match match = null!;

    public MyGame(INetcodeSession<MyGameInput> session)
    {
        graphics = new(this);
        this.session = session;
        // MonoGame defaults: IsFixedTimeStep = true, TargetElapsedTime = 1/60 s
    }

    protected override void Initialize()
    {
        base.Initialize(); // calls LoadContent
        session.Start();
    }

    protected override void LoadContent()
    {
        spriteBatch = new(GraphicsDevice);
        match = new(session);
        session.SetHandler(match);
    }

    protected override void Update(GameTime gameTime)
    {
        match.Update(gameTime.ElapsedGameTime);
        base.Update(gameTime);
    }

    protected override void Draw(GameTime gameTime)
    {
        GraphicsDevice.Clear(Color.Black);
        spriteBatch.Begin();
        match.Draw(spriteBatch);
        spriteBatch.End();
        base.Draw(gameTime);
    }

    protected override void Dispose(bool disposing)
    {
        session.Dispose();
        base.Dispose(disposing);
    }
}
```

The entry point builds the session and runs the game, like `SpaceWar/Program.cs`:

```csharp
using System.Net;
using Backdash;

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(9000)
    .WithInputDelayFrames(2)
    .WithPlayers(
        NetcodePlayer.CreateLocal(),
        NetcodePlayer.CreateRemote(IPEndPoint.Parse("127.0.0.1:9001"))
    )
    .ForRemote()
    .Build();

using MyGame game = new(session);
game.Run();
```

## Console loop skeleton

ConsoleGame has no engine: it uses a `PeriodicTimer` as a fixed-step loop and a `CancellationTokenSource` (cancelled
with Ctrl+C) to stop it. The structure of `ConsoleGame/Program.cs` and `ConsoleGame/Game.cs`, reduced:

```csharp
using System.Net;
using Backdash;
using Backdash.Serialization;

using CancellationTokenSource cts = new();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(9000)
    .WithInputDelayFrames(2)
    .WithPlayers(
        NetcodePlayer.CreateLocal(),
        NetcodePlayer.CreateRemote(IPEndPoint.Parse("127.0.0.1:9001"))
    )
    .ForRemote()
    .Build();

ConsoleMatch match = new(session);
session.SetHandler(match);
session.Start(cts.Token);

await match.Run(cts.Token);

session.Dispose();
await session.WaitUntilFinish();

public sealed class ConsoleMatch(INetcodeSession<MyGameInput> session) : INetcodeSessionHandler
{
    readonly MyGameState gameState = new();
    readonly NetcodePlayer localPlayer = session.GetLocalPlayer()
                                         ?? throw new InvalidOperationException("no local player");

    public async Task Run(CancellationToken ct)
    {
        var frameDuration = FrameTime.ToDuration(1, session.TargetFrameRate);
        using PeriodicTimer timer = new(frameDuration);
        try
        {
            do Update();
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException)
        {
            // stopped with Ctrl+C
        }
    }

    void Update()
    {
        session.BeginFrame();

        if (session.AddLocalInput(localPlayer, ReadInput()) is ResultCode.Ok
            && session.SynchronizeInputs() is ResultCode.Ok)
            Step();

        Draw();
    }

    void Step()
    {
        gameState.Update(session.CurrentInputs);
        session.AdvanceFrame();
    }

    void Draw() { /* write gameState to the console */ }

    static MyGameInput ReadInput()
    {
        var input = MyGameInput.None;
        if (!Console.KeyAvailable) return input;
        var key = Console.ReadKey(true).Key;
        if (key is ConsoleKey.LeftArrow) input |= MyGameInput.Left;
        if (key is ConsoleKey.RightArrow) input |= MyGameInput.Right;
        if (key is ConsoleKey.Spacebar) input |= MyGameInput.Fire;
        return input;
    }

    public void AdvanceFrame()
    {
        session.SynchronizeInputs();
        Step();
    }

    public void SaveState(Frame frame, ref readonly BinaryBufferWriter writer) => gameState.Save(in writer);
    public void LoadState(Frame frame, ref readonly BinaryBufferReader reader) => gameState.Load(in reader);
    public void TimeSync(FrameSpan framesAhead) => Thread.Sleep(framesAhead.Duration(session.TargetFrameRate));
    public void OnSessionStart() { }
    public void OnSessionClose() { }
    public void OnPeerEvent(NetcodePlayer player, in PeerEventInfo evt) { }
}
```

`MyGameInput` and `MyGameState` are the same types as in the MonoGame skeleton.

## Godot

A Godot sample is available in a separate repository:
[Delta3-Studio/BackdashGodotSample](https://github.com/Delta3-Studio/BackdashGodotSample).

The same pattern applies: use `_PhysicsProcess` as the fixed tick, with the physics tick rate set to the session frame
rate. Call `BeginFrame`, add the local input, synchronize, step the simulation and call `AdvanceFrame` from there, and
draw from the game state in the rendering code. Keep the game state in plain C# data that you can save and load,
instead of relying on the engine's physics state, so it can be restored in a rollback. Refer to that repository for the
actual code.

## See also

- [Getting Started](getting_started.md)
- [Session Modes](session_modes.md)
- [Connection Events](connection_events.md)
- [State Management](state_management.md)
- [Lobby and NAT Traversal](lobby.md)
- [Troubleshooting](troubleshooting.md)
