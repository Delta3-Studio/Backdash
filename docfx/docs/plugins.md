# Plugins

A plugin is an object that the session calls at fixed points in its lifetime: when it starts, when it closes,
when a remote endpoint is added or closed, and at the beginning of every frame. Plugins let an integration
(a transport, a platform SDK, a diagnostics tool) react to the session without wrapping your game loop.

This page covers the generic [`INetcodePlugin`](xref:Backdash.Options.INetcodePlugin) API and then the
[Backdash.Gns](https://github.com/nalchi-net/Backdash.Gns) integration, which uses a plugin together with a
[custom transport](custom_transport.md) to run Backdash over Steam networking.

## The `INetcodePlugin` interface

[`INetcodePlugin`](xref:Backdash.Options.INetcodePlugin) lives in the `Backdash.Options` namespace and extends
`IDisposable`:

| Hook | Called when |
|---|---|
| [`OnSessionStart`](xref:Backdash.Options.INetcodePlugin.OnSessionStart*) | [`INetcodeSession.Start`](xref:Backdash.INetcodeSession.Start*) is called, before the background network tasks start. |
| [`OnSessionClose`](xref:Backdash.Options.INetcodePlugin.OnSessionClose*) | The session is disposed, before the endpoints are closed. |
| [`OnEndpointAdded`](xref:Backdash.Options.INetcodePlugin.OnEndpointAdded*) | A remote player or spectator is added to the session, or a spectator session is created for its host. |
| [`OnEndpointClosed`](xref:Backdash.Options.INetcodePlugin.OnEndpointClosed*) | A remote endpoint is shut down. |
| [`OnFrameBegin`](xref:Backdash.Options.INetcodePlugin.OnFrameBegin*) | At the start of every [`BeginFrame`](xref:Backdash.INetcodeSession.BeginFrame*) call. Optional: it has an empty default implementation. |

Every hook receives the [`INetcodeSession`](xref:Backdash.INetcodeSession). The endpoint hooks also receive the
`System.Net.EndPoint` of the peer and its [`NetcodePlayer`](xref:Backdash.NetcodePlayer).
`OnFrameBegin` also receives `isSynchronizing`, which is `true` while the session is still synchronizing with its peers.

### When the hooks run

Only network sessions call plugins: [remote and spectator sessions](session_modes.md). Local, sync-test, and replay
sessions ignore the plugin.

For a remote session, the order is:

1. **`Build()`**: the session is created, then every player passed to `WithPlayers` is added.
   `OnEndpointAdded` runs for each remote player and spectator **before** `OnSessionStart`.
   Players added later with `AddPlayer` also trigger `OnEndpointAdded`.
2. **`Start()`**: `OnSessionStart` runs, then the background network tasks start.
3. **Every `BeginFrame()`**: `OnFrameBegin` runs first, on the thread that calls `BeginFrame` (your game loop).
4. **`Dispose()`**: `OnSessionClose` runs first, then `OnEndpointClosed` runs once for every remote player and
   spectator. After that, the session calls the plugin's `Dispose()`.

A spectator session calls `OnEndpointAdded` for its host when it is built, and `OnSessionClose`,
`OnEndpointClosed` for the host, and then `Dispose()` when it is disposed.

`OnEndpointClosed` does **not** run as soon as a peer disconnects. It runs when the session closes, or when a new
spectator takes the slot of a removed one. To react to disconnections as they happen, use
[connection events](connection_events.md).

> [!WARNING]
> Exceptions thrown from any plugin hook (including `OnFrameBegin` and `Dispose`) are caught and written to the
> session log at the `Error` level. They do not stop the session, so a failing plugin can go unnoticed if logging is
> disabled (see [Logging](logging.md)).

> [!TIP]
> Release your plugin's resources in `OnSessionClose` or `Dispose`. Make `Dispose` safe to call more than once, as the
> Steam plugin below does.

## Registering a plugin

Use [`UsePlugin`](xref:Backdash.NetcodeSessionBuilder%601.UsePlugin*) on the session builder. It has two overloads:
one takes an instance and one creates the plugin with its parameterless constructor:

```csharp
using System.Net;
using Backdash;

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(9000)
    .WithPlayers(
        NetcodePlayer.CreateLocal(),
        NetcodePlayer.CreateRemote(IPAddress.Parse("10.0.0.2"), 9000)
    )
    .UsePlugin<ConnectionLogPlugin>() // or .UsePlugin(new ConnectionLogPlugin())
    .Build();
```

Both overloads set [`ServicesConfig<TInput>.Plugin`](xref:Backdash.Options.ServicesConfig%601.Plugin), so you can
also assign it inside [`ConfigureServices`](xref:Backdash.NetcodeSessionBuilder%601.ConfigureServices*).

> [!WARNING]
> A session has **one** plugin slot. Each `UsePlugin` call replaces the previous plugin, including one registered by an
> extension method such as `UseGameNetworkingSockets()` (see [below](#what-usegamenetworkingsockets-configures)).
> To use more than one plugin, combine them in a single plugin (see
> [Combining plugins](#combining-plugins)).

> [!NOTE]
> The builder keeps the plugin instance. If you call `Build()` more than once on the same builder, all the sessions
> share that instance, and each session disposes it when it is disposed. Use a new builder (or a new plugin instance)
> for each session if your plugin can't be reused after `Dispose`.

### Plugin data with `NetcodeOptions.Meta`

[`NetcodeOptions.Meta`](xref:Backdash.Options.NetcodeOptions.Meta) is a `Dictionary<string, object>` for your own
data. Backdash never reads it. Each `Build()` gets its own copy of the dictionary, together with the rest of the options.

Plugin hooks do not receive the options. Pass the data to the plugin's constructor, or read `Meta` from a component
that receives the options, such as a [socket factory](custom_transport.md), whose `Create` method gets the
[`NetcodeOptions`](xref:Backdash.Options.NetcodeOptions):

```csharp
var builder = RollbackNetcode
    .WithInputType<MyGameInput>()
    .Configure(options => options.Meta["region"] = "eu-west");
```

## Writing a plugin

This plugin tracks the endpoints and writes to the session log:

```csharp
using System.Net;
using Backdash;
using Backdash.Options;

public sealed class ConnectionLogPlugin : INetcodePlugin
{
    readonly HashSet<EndPoint> endpoints = [];

    public void OnSessionStart(INetcodeSession session) =>
        session.WriteLog(LogLevel.Information, $"[plugin] session started with {endpoints.Count} endpoint(s)");

    public void OnSessionClose(INetcodeSession session) =>
        session.WriteLog(LogLevel.Information, $"[plugin] session closed at frame {session.CurrentFrame}");

    public void OnEndpointAdded(INetcodeSession session, EndPoint endpoint, NetcodePlayer player)
    {
        endpoints.Add(endpoint);
        session.WriteLog(LogLevel.Information, $"[plugin] added {player} at {endpoint}");
    }

    public void OnEndpointClosed(INetcodeSession session, EndPoint endpoint, NetcodePlayer player) =>
        endpoints.Remove(endpoint);

    // optional: runs on the game loop thread, at the start of every BeginFrame()
    public void OnFrameBegin(INetcodeSession session, bool isSynchronizing)
    {
    }

    public void Dispose() => endpoints.Clear();
}
```

The endpoint is the same object that was passed to `NetcodePlayer.CreateRemote` or `CreateSpectator`. A plugin for a
custom transport can cast it to its own `EndPoint` type, as the Steam plugin does with `SteamEndPoint`.

### Combining plugins

Because there is only one plugin slot, use a small composite to run several plugins:

```csharp
using System.Net;
using Backdash;
using Backdash.Options;

public sealed class CompositePlugin(params INetcodePlugin[] plugins) : INetcodePlugin
{
    public void OnSessionStart(INetcodeSession session)
    {
        foreach (var plugin in plugins) plugin.OnSessionStart(session);
    }

    public void OnSessionClose(INetcodeSession session)
    {
        foreach (var plugin in plugins) plugin.OnSessionClose(session);
    }

    public void OnEndpointAdded(INetcodeSession session, EndPoint endpoint, NetcodePlayer player)
    {
        foreach (var plugin in plugins) plugin.OnEndpointAdded(session, endpoint, player);
    }

    public void OnEndpointClosed(INetcodeSession session, EndPoint endpoint, NetcodePlayer player)
    {
        foreach (var plugin in plugins) plugin.OnEndpointClosed(session, endpoint, player);
    }

    public void OnFrameBegin(INetcodeSession session, bool isSynchronizing)
    {
        foreach (var plugin in plugins) plugin.OnFrameBegin(session, isSynchronizing);
    }

    public void Dispose()
    {
        foreach (var plugin in plugins) plugin.Dispose();
    }
}
```

## Steam networking with Backdash.Gns

[Backdash.Gns](https://github.com/nalchi-net/Backdash.Gns) is a community integration that runs Backdash over
[Steam Networking Messages](https://partner.steamgames.com/doc/api/ISteamNetworkingMessages) instead of raw UDP.
It uses [GnsSharp](https://github.com/nalchi-net/GnsSharp), a C# binding for Valve's GameNetworkingSockets and the
Steamworks SDK.

With it:

- Peers are addressed by **Steam identity** (for example a Steam ID) instead of an IP address and port.
- Packets go through Steam's networking stack. The [sample](#the-sample) also sets up Steam's relay network
  (`InitRelayNetworkAccess`), so players do not exchange IP addresses or open ports.
- The rest of your code stays the same: same session handler, inputs, and game loop as in [Getting Started](getting_started.md).

It has two parts:

- `SteamSocket` / `SteamSocketFactory`: a [custom transport](custom_transport.md) that sends and receives Backdash
  packets with `ISteamNetworkingMessages`.
- `SteamSessionPlugin`: an [`INetcodePlugin`](xref:Backdash.Options.INetcodePlugin) that manages the Steam
  Networking Messages sessions with each peer.

> [!NOTE]
> Backdash.Gns is maintained in its own repository and is published as a prerelease. Only the **Steamworks SDK**
> backend is supported. The open-source standalone GameNetworkingSockets library is not supported yet
> (see [Backdash.Gns#1](https://github.com/nalchi-net/Backdash.Gns/issues/1)).
> Each Backdash.Gns release is built against a specific Backdash version (see its `Directory.Build.props`). Check that
> it works with the Backdash version you use.

### Installation

Pick the package for your platform (each one depends on the matching `GnsSharp.Steamworks.*` package and on Backdash):

```sh
dotnet add package Backdash.Gns.Steamworks.Win64 --prerelease    # Windows 64-bit
dotnet add package Backdash.Gns.Steamworks.Win32 --prerelease    # Windows 32-bit
dotnet add package Backdash.Gns.Steamworks.Posix64 --prerelease  # POSIX 64-bit
dotnet add package Backdash.Gns.Steamworks.Posix32 --prerelease  # POSIX 32-bit
```

The packages target `net9.0`.

### Prerequisites

Before you build the session, your game must:

1. **Initialize the Steam API** with `SteamAPI.Init()` or `SteamAPI.InitEx(...)` from GnsSharp.
   The Steamworks native library (`steam_api64.dll`, `libsteam_api.so`, ...) must be loadable, and Steam needs to
   know your app id. The sample sets the `SteamAppId` and `SteamGameId` environment variables to `480`
   (Valve's public *Spacewar* test app) before initializing, and loads the native library from its output folder.
   This requires a running Steam client with a logged-in user.
2. **Call `SteamAPI.RunCallbacks()` regularly** for as long as the session is running. The plugin accepts incoming
   Steam message sessions from a Steam callback, and callbacks only run when you pump them.

If Steam is not initialized:

- `Build()` throws `InvalidOperationException` ("ISteamNetworkingMessages.User is null. Call SteamAPI.Init() or
  SteamAPI.InitEx() beforehand."), because the socket is created when the session is built.
- `SteamSessionPlugin.OnSessionStart` fails with the same kind of error, which the session only logs (see
  [When the hooks run](#when-the-hooks-run)).

See the [GnsSharp repository](https://github.com/nalchi-net/GnsSharp) for how to initialize it.

### Configuring a session

Call the `UseGameNetworkingSockets()` extension method (namespace `Backdash.Gns`) on the builder, and use
`SteamEndPoint` for remote players:

```csharp
using Backdash;
using Backdash.Gns;
using GnsSharp;

// Backdash.Gns uses the session port as the Steam Networking Messages channel
const int channel = 1;

SteamNetworkingIdentity peerIdentity = default;
peerIdentity.ParseString("steamid:76561198951047696");

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .UseGameNetworkingSockets()
    .WithPort(channel)
    .WithPlayers(
        NetcodePlayer.CreateLocal(),
        NetcodePlayer.CreateRemote(new SteamEndPoint(peerIdentity, channel))
    )
    .ForRemote()
    .Build();
```

The rest is the same as with UDP: set the handler, call `Start()`, and run your game loop with `BeginFrame()`,
`AddLocalInput()`, `SynchronizeInputs()`, and `AdvanceFrame()`.

> [!WARNING]
> Every peer must call `WithPort` with the **same non-zero value**. `SteamSocket` sends and receives on the channel
> equal to the session's local port, not on `SteamEndPoint.Channel`. If you leave the port at `0`, Backdash picks a
> free UDP port, which is a different number on each machine, and the peers never receive each other's packets.
> Pass the same value to `SteamEndPoint` so the two stay consistent.

Spectators work the same way: `NetcodePlayer.CreateSpectator(steamEndPoint)` on the host and
`.ForSpectator(hostSteamEndPoint)` on the spectator.

### Addressing players with `SteamEndPoint`

`SteamEndPoint` is a `System.Net.EndPoint` that wraps a GnsSharp `SteamNetworkingIdentity` and a channel number:

| Member | Description |
|---|---|
| `SteamEndPoint(SteamNetworkingIdentity identity, int channel)` | Creates an endpoint for a Steam identity. |
| `SteamEndPoint.Parse(int channel, string s)` | Parses an identity string such as `steamid:76561198951047696`. Throws `InvalidOperationException` if it is invalid. |
| `SteamEndPoint.TryParse(int channel, string? s, out SteamEndPoint? result)` | Same as `Parse`, without throwing. |
| `Identity` / `Channel` | The wrapped identity and channel. |
| `Serialize()` | Returns a `SocketAddress` whose bytes are the raw `SteamNetworkingIdentity`. This is how Backdash matches incoming packets to players. |

Parsing uses `SteamNetworkingIdentity.ParseString`, so it accepts the identity string formats that Steam accepts.
With Steamworks you normally use `steamid:<64-bit Steam ID>`.

```csharp
var opponent = SteamEndPoint.Parse(channel, "steamid:76561198951047696");
var player = NetcodePlayer.CreateRemote(opponent);
```

Backdash.Gns does not include matchmaking. Your game exchanges Steam IDs on its own (for example through a Steam
lobby or the friends list) before it builds the session.

`SteamNetworkingIdentityExtensions` provides `ToSocketAddress()` and `AsSteamNetworkingIdentity()` to convert between
a `SteamNetworkingIdentity` and the `SocketAddress` that Backdash passes to the socket.

### What `UseGameNetworkingSockets()` configures

[`UseGameNetworkingSockets()`](https://github.com/nalchi-net/Backdash.Gns/blob/main/Backdash.Gns/NetcodeSessionBuilderExtensions.cs)
is a short wrapper around public builder APIs:

```csharp
builder
    .ConfigureServices(services => services.PeerSocketFactory = new SteamSocketFactory())
    .ConfigureProtocol(protocol => protocol.ReceiveSocketAddressSize = Unsafe.SizeOf<SteamNetworkingIdentity>())
    .UsePlugin<SteamSessionPlugin>();
```

1. **Socket factory**: replaces the UDP socket with `SteamSocket`
   (see [Custom Transport](custom_transport.md#real-world-example-steamsocket)).
   - Sends with `ISteamNetworkingMessages.SendMessageToUser` using `UnreliableNoNagle | AutoRestartBrokenSession`.
   - Receives with `ReceiveMessagesOnChannel`.
   - A non-`OK` `EResult` when sending becomes a `SteamEResultException`, which the session logs before it drops that
     packet.
2. **Receive address size**: sets
   [`ProtocolOptions.ReceiveSocketAddressSize`](xref:Backdash.Options.ProtocolOptions.ReceiveSocketAddressSize) to the
   size of a `SteamNetworkingIdentity`, so received addresses have the same size as `SteamEndPoint.Serialize()`.
3. **Plugin**: registers `SteamSessionPlugin`, which:
   - in `OnEndpointAdded` / `OnEndpointClosed`, keeps a set of the peers' identities. It throws if the endpoint is not a
     `SteamEndPoint`, so every remote player and spectator must use one.
   - in `OnSessionStart`, registers a global `MessagesSessionRequest` callback that accepts a message session only from
     those identities. Requests from anyone else are ignored.
   - in `OnSessionClose` (and `Dispose`), removes the callback and calls `CloseSessionWithUser` for each peer.

> [!WARNING]
> `SteamSessionPlugin` refuses to start if a global `MessagesSessionRequest` callback is already registered, so it
> does not overwrite one that is in use. That means you can run only one Backdash.Gns session at a time, and your own
> code should not set that callback while a session is running. Since start errors are only logged, check the session
> log if peers never connect.
>
> Calling `UsePlugin` **after** `UseGameNetworkingSockets()` replaces `SteamSessionPlugin`. To add your own plugin, combine
> it with `new SteamSessionPlugin()` in a [composite plugin](#combining-plugins).

### The sample

[Backdash.Gns.Sample](https://github.com/lucasteles/Backdash.Gns.Sample) is a two-player console game (move around a
grid to reach a target) that uses Backdash.Gns. It is the Backdash console sample, ported to Steam. The parts that
matter for Steam are:

**`Steam.cs`**: setup and endpoint parsing.

- The constructor sets the `SteamAppId` and `SteamGameId` environment variables (`480`). It then loads
  `SteamSdk/Lib/win64/steam_api64.dll` from the output folder with `NativeLibrary.Load`, and calls `SteamAPI.InitEx`.
  The native libraries are in the project and copied to the output folder. The path is hard-coded for Windows 64-bit.
- `Auth()` calls `ISteamNetworkingUtils.User.InitRelayNetworkAccess()`, then checks
  `ISteamNetworkingSockets.User.GetAuthenticationStatus` every 100 ms until it is `Current`. If the status is anything
  other than waiting, attempting, or retrying, it calls `InitRelayNetworkAccess()` again.
- `ParseEndPoint` turns a string such as `steamid:7656...` into a `SteamEndPoint`.
- `Dispose()` calls `SteamAPI.Shutdown()`.

**`SteamCallbackRunner.cs`**: a `Task.Run` loop that calls `SteamAPI.RunCallbacks()` 120 times per second until the
cancellation token fires. This satisfies the [prerequisite](#prerequisites) above.

**`Program.cs`**: the startup order.

```csharp
using Steam steam = new(/* app id, channel, ... */);      // 1. init Steam
var callbackRunner = SteamCallbackRunner.Run(cts.Token);   // 2. start pumping callbacks
await steam.Auth();                                        // 3. wait for Steam networking auth

var session = RollbackNetcode                              // 4. build the session
    .WithInputType<GameInput>()
    .WithPort(port)
    .WithInputDelayFrames(2)
    .WithLogLevel(LogLevel.Information)
    .WithPackageStats()
    .UseGameNetworkingSockets()
    .WithFileLogWriter($"logs/log_game_player_{port}.log", append: false)
    .WithPlayers(players)                                  // NetcodePlayer with SteamEndPoint
    .ForRemote()
    .Build();

Game game = new(session, cts);
session.SetHandler(game);                                  // 5. handler, start, game loop
session.Start(cts.Token);
await game.Run(cts.Token);
```

`Game.cs` and `GameLogic.cs` are the same as in a UDP game: an
[`INetcodeSessionHandler`](xref:Backdash.INetcodeSessionHandler) that saves and loads state, handles peer events,
and runs a 60 FPS loop with `BeginFrame` / `AddLocalInput` / `SynchronizeInputs` / `AdvanceFrame`.
Nothing in the game code depends on Steam.

#### Running it

You need two machines, each running Steam and logged in with a **different** Steam account, and each player's
Steam ID.

The published version of the sample reads its setup from the command line:

```
<port> <player-count> play <player> <player> ...
<port> <player-count> spectate <host>
```

Each `<player>` is `local`, a Steam identity such as `steamid:<id>` for a remote player, or `s:steamid:<id>` for a
spectator. The player order must be the same on both machines. Player 1 is listed first on both:

```sh
# machine A (player 1)
dotnet run -- 1 2 play local steamid:<steam id of B>

# machine B (player 2)
dotnet run -- 1 2 play steamid:<steam id of A> local
```

The repository also has `start_2players_steamid.cmd`, which asks for the peer's Steam ID and your player index and
then starts the game. That script passes port `0`. With current Backdash versions, use the same non-zero port on both
machines instead (see the warning in [Configuring a session](#configuring-a-session)).

> [!NOTE]
> The sample references an earlier Backdash.Gns prerelease (`0.1.0-alpha.2`) and the Backdash API of that time. For
> example, it calls `session.WaitToStop()`, which is
> [`WaitUntilFinish()`](xref:Backdash.INetcodeSession.WaitUntilFinish*) in current Backdash. Check its source for the
> exact arguments before you run it.

## See also

- [Custom Transport](custom_transport.md): how `IPeerSocket` and `IPeerSocketFactory` work.
- [Configuration](configuration.md): builder options and `ServicesConfig`.
- [Connection Events](connection_events.md): reacting to peers connecting and disconnecting.
- [Logging](logging.md): seeing plugin errors.
