# Platform Networking (Steam and EOS)

Backdash can run its sessions over the networking of a game platform instead of raw UDP. Peers are addressed by their
platform user ID, the platform handles NAT traversal and relays, and players never exchange IP addresses or open ports.
Your game code stays the same: same session handler, inputs, and game loop as in [Getting Started](getting_started.md).

| Package | Platform | Transport |
|---|---|---|
| [Backdash.Steamworks](#steam-with-backdashsteamworks) | Steam | [Steam Networking Messages](https://partner.steamgames.com/doc/api/ISteamNetworkingMessages) |
| [Backdash.EOS](#epic-online-services-with-backdasheos) | Epic Online Services (any store) | [EOS P2P](https://dev.epicgames.com/docs/game-services/p-2-p) |

Both packages work with **any wrapper** of the platform SDK: they bind only the few native functions they need, and
use the platform instance your game already initialized with its own wrapper (Steamworks.NET, Facepunch.Steamworks,
the EOS C# SDK, ...). Each one is a [custom transport](custom_transport.md) plus a [plugin](plugins.md), configured by a
single builder extension method.

> [!NOTE]
> Only 64-bit Windows, Linux and macOS are supported. The platform's native library (`steam_api64.dll`,
> `EOSSDK-Win64-Shipping.dll`, ...) must be next to your executable: your platform wrapper usually already requires it.

For other message based services (relays, PlayFab Party, console SDKs, ...), see
[`MessagePeerSocket`](custom_transport.md#message-based-transports-messagepeersocket).

## Common rules

- **The session port is the platform channel.** Both platforms filter the messages by a small channel number, and the
  session uses its port (`WithPort`) as that channel. Set it explicitly, to the **same value on every peer**: if you
  leave it at `0`, Backdash picks a free UDP port, which differs on each machine.
- **Addressing.** Create the remote players and spectators with the package's `EndPoint` type: `SteamEndPoint` or
  `EosEndPoint`. The plugin throws for any other endpoint type.
- **Matchmaking is not included.** Exchange the user IDs on your own (a lobby, the friends list, your backend, ...)
  before building the session.
- **One plugin slot.** The extension method registers the package's plugin. Calling `UsePlugin` afterwards replaces it:
  to add your own plugin, [combine them](plugins.md#combining-plugins).

## Steam with Backdash.Steamworks

```sh
dotnet add package Backdash.Steamworks --prerelease
```

Your game initializes Steam (`SteamAPI.Init`) with its Steamworks wrapper, and keeps running the Steam callbacks
(`SteamAPI.RunCallbacks`) during the session. Then:

```csharp
using Backdash;
using Backdash.Steamworks;

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(1) // the Steam Networking Messages channel: the same on every peer
    .UseSteamworks()
    .WithPlayers(
        NetcodePlayer.CreateLocal(),
        NetcodePlayer.CreateRemote(new SteamEndPoint(remoteSteamId)))
    .ForRemote()
    .Build();
```

[`SteamEndPoint`](https://github.com/Delta3-Studio/Backdash/blob/master/src/Backdash.Steamworks/SteamEndPoint.cs)
takes the raw 64-bit Steam ID: `new SteamEndPoint(cSteamId.m_SteamID)` with Steamworks.NET,
`new SteamEndPoint(steamId.Value)` with Facepunch.Steamworks, or `SteamEndPoint.Parse("76561198000000000")`.

`UseSteamworks(autoAcceptSessions = true, pollInterval = null)` configures:

- **`SteamSocketFactory`**: a socket that sends with `SendMessageToUser` (unreliable, no Nagle) and receives with
  `ReceiveMessagesOnChannel` on the session channel. Steam can be called from any thread, so the socket polls Steam
  from the session receive loop, woken up on every `BeginFrame` and at least every `pollInterval` (1 ms by default).
  Transient send failures (no connection yet, rate limits, ...) drop the packet like a lost UDP datagram.
- **`SteamSessionPlugin`**: accepts the Steam session requests from the session peers, and only them, through the
  global `MessagesSessionRequest` callback (run by `SteamAPI.RunCallbacks`). If your game already installed its own
  callback, it is left untouched. When the session is disposed, it closes the session channel with each peer, so the
  other channels your game uses with the same users keep working.

The [SteamworksConsole sample](https://github.com/Delta3-Studio/Backdash/tree/master/samples/integrations/SteamworksConsole)
plays the console game over Steam, with Steamworks.NET.

> [!NOTE]
> [Backdash.Gns](https://github.com/nalchi-net/Backdash.Gns) is a community alternative built on
> [GnsSharp](https://github.com/nalchi-net/GnsSharp). See [Plugins](plugins.md#steam-networking-with-backdashgns).

## Epic Online Services with Backdash.EOS

```sh
dotnet add package Backdash.EOS --prerelease
```

Your game creates the EOS platform, logs the user in with **EOS Connect** (which gives the Product User ID used by
the P2P interface), and keeps ticking the platform (`EOS_Platform_Tick`) during the session. Then:

```csharp
using Backdash;
using Backdash.EOS;

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(1) // the EOS P2P channel (0 to 255): the same on every peer
    .UseEpicOnlineServices(platform.InnerHandle, localUserId.ToString())
    .WithPlayers(
        NetcodePlayer.CreateLocal(),
        NetcodePlayer.CreateRemote(new EosEndPoint(remoteUserId.ToString())))
    .ForRemote()
    .Build();
```

`platform.InnerHandle` is the native `EOS_HPlatform` handle, and
[`EosEndPoint`](https://github.com/Delta3-Studio/Backdash/blob/master/src/Backdash.EOS/EosEndPoint.cs) takes the
Product User ID string (`ProductUserId.ToString()` with the official C# SDK).

### Threading: frames on the EOS thread

Unlike Steam, the EOS SDK must be called from the thread that ticks the platform. So the session never calls EOS from
its network threads: the packets wait in queues, and are exchanged with EOS by the plugin hooks, on the game thread:

- [`BeginFrame`](xref:Backdash.INetcodeSession.BeginFrame*) sends the queued packets and receives the new ones
  (`OnFrameBegin`);
- [`AdvanceFrame`](xref:Backdash.INetcodeSession.AdvanceFrame*) sends the inputs added in the frame right away
  (`OnFrameEnd`), so they don't wait for the next frame;
- [`Pump`](xref:Backdash.INetcodeSession.Pump*) exchanges the packets without advancing a frame (`OnPump`).

> [!IMPORTANT]
> Call `BeginFrame`, `AdvanceFrame` and `Pump` on the **same thread that ticks the EOS platform**, usually your game
> loop. Tick EOS on every frame, and call `session.Pump()` while the game waits without advancing frames (paused,
> loading, or waiting in [`TimeSync`](xref:Backdash.INetcodeSessionHandler.TimeSync*)), or the peers stop hearing
> from each other.

```csharp
// game loop, on one thread
while (running)
{
    platform.Tick();

    if (paused)
        session.Pump();
    else
        RunFrame(); // BeginFrame, AddLocalInput, SynchronizeInputs, AdvanceFrame
}
```

### What `UseEpicOnlineServices` configures

It creates an
[`EosP2PTransport`](https://github.com/Delta3-Studio/Backdash/blob/master/src/Backdash.EOS/EosP2PTransport.cs),
which is both the socket factory and the plugin of the session:

- **Socket**: a [`MessagePeerSocket`](custom_transport.md#message-based-transports-messagepeersocket) in queued mode.
  The packets are sent unreliable and unordered on the EOS P2P socket `Backdash` (`EosP2POptions.SocketName`), on the
  session channel. Packets EOS cannot send (no connection yet, rate limits, ...) are dropped like lost UDP datagrams.
- **Plugin**: pumps the packets on every frame hook, accepts the incoming connection requests from the session peers
  (and only them), and closes the socket connections when the session is disposed.

Pass an `EosP2POptions` to change the socket name, disable the automatic connection accepting, or change the queue
sizes. Use one transport per session.

The [EosConsole sample](https://github.com/Delta3-Studio/Backdash/tree/master/samples/integrations/EosConsole) plays
the console game over EOS, with the official EOS C# SDK. Its README explains how to set up an EOS product, and how to
run two players on the same machine with the Developer Authentication Tool.

## See also

- [Plugins](plugins.md): the session hooks used by these integrations.
- [Custom Transport](custom_transport.md): how sockets work, and `MessagePeerSocket` for other services.
- [Lobby and NAT Traversal](lobby.md): connecting peers over UDP without a platform.
