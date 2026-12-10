# Backdash.EOS

[Epic Online Services P2P](https://dev.epicgames.com/docs/game-services/p-2-p) transport for
[Backdash](https://github.com/Delta3-Studio/Backdash): run rollback sessions between EOS users, with NAT traversal
and the EOS relays (no port forwarding). EOS is free and works on any store.

It works with **any EOS SDK wrapper** (the official C# SDK, the PlayEveryWare Unity plugin, etc.): it binds only the
few `EOSSDK` functions it needs, and uses the EOS platform your game already created.

## Install

```sh
dotnet add package Backdash.EOS --prerelease
```

Requirements:

- 64-bit Windows, Linux or macOS.
- The EOS SDK native library (`EOSSDK-Win64-Shipping.dll`, `libEOSSDK-Linux-Shipping.so` or
  `libEOSSDK-Mac-Shipping.dylib`) next to your executable. Your EOS wrapper usually already requires it.

## Usage

```csharp
using Backdash;
using Backdash.EOS;

// 1. Create the EOS platform and log the user in with EOS Connect, using your wrapper
// 2. Keep ticking the platform (EOS_Platform_Tick) during the session

var session = RollbackNetcode
    .WithInputType<GameInput>()
    // The port is the EOS P2P channel (0 to 255): use the same value on every peer
    .WithPort(1)
    .UseEpicOnlineServices(platform.InnerHandle, localUserId.ToString())
    .WithPlayers(
        NetcodePlayer.CreateLocal(),
        NetcodePlayer.CreateRemote(new EosEndPoint(remoteUserId.ToString())))
    .ForRemote()
    .Build();
```

`EosEndPoint` takes the Product User ID string (`ProductUserId.ToString()` with the official C# SDK).

### Threading

The EOS SDK must be called from the thread that ticks the platform. So the session never calls EOS from its network
threads: the packets are exchanged with EOS when the game calls `session.BeginFrame()` and `session.AdvanceFrame()`.
**Call them on the same thread that ticks the EOS platform** (usually the game loop).

While the game does not advance frames (e.g. paused or loading), call `session.Pump()` on that same thread to keep
exchanging packets.

### What `UseEpicOnlineServices` configures

- `EosP2PTransport` as the socket factory: the session sends and receives unreliable packets on the EOS P2P socket
  `Backdash` (see `EosP2POptions.SocketName`), on the channel of the session port.
- `EosP2PTransport` as the session plugin: it pumps the packets on every frame (and on `session.Pump()`), accepts the connection requests from
  the session peers (only them), and closes the socket connections when the session is disposed.
