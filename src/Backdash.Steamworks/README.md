# Backdash.Steamworks

[Steam Networking Messages](https://partner.steamgames.com/doc/api/ISteamNetworkingMessages) transport for
[Backdash](https://github.com/Delta3-Studio/Backdash): run rollback sessions between Steam users, through the Steam
relay network (no port forwarding, no exposed IP addresses).

It works with **any Steamworks wrapper** ([Steamworks.NET](https://github.com/rlabrecque/Steamworks.NET),
[Facepunch.Steamworks](https://github.com/Facepunch/Facepunch.Steamworks), etc.): it binds only the few
`steam_api` functions it needs, and uses the Steam instance your game already initialized.

## Install

```sh
dotnet add package Backdash.Steamworks --prerelease
```

Requirements:

- 64-bit Windows, Linux or macOS.
- The Steamworks SDK redistributable (`steam_api64.dll`, `libsteam_api.so` or `libsteam_api.dylib`) next to your
  executable. Your Steamworks wrapper usually already requires it.

## Usage

```csharp
using Backdash;
using Backdash.Steamworks;

// 1. Initialize Steam with your wrapper, e.g. Steamworks.NET: SteamAPI.Init()
// 2. Keep running the Steam callbacks (SteamAPI.RunCallbacks()) during the session

var session = RollbackNetcode
    .WithInputType<GameInput>()
    // The port is the Steam Networking Messages channel: use the same value on every peer
    .WithPort(1)
    .UseSteamworks()
    .WithPlayers(
        NetcodePlayer.CreateLocal(),
        NetcodePlayer.CreateRemote(new SteamEndPoint(remoteSteamId)))
    .ForRemote()
    .Build();
```

`SteamEndPoint` takes the raw 64-bit Steam ID:

| Wrapper             | Conversion                                |
|---------------------|-------------------------------------------|
| Steamworks.NET      | `new SteamEndPoint(cSteamId.m_SteamID)`   |
| Facepunch.Steamworks| `new SteamEndPoint(steamId.Value)`        |
| Text                | `SteamEndPoint.Parse("76561198000000000")` |

`UseSteamworks()` configures:

- `SteamSocketFactory`: a socket sending and receiving Steam Networking Messages on the session channel.
- `SteamSessionPlugin`: accepts the Steam session requests from the session peers (only them), and closes the
  session channel with each peer when the session ends. If your game already installed its own
  `MessagesSessionRequest` callback, it is left untouched.

See the [sample](https://github.com/Delta3-Studio/Backdash/tree/master/samples/integrations/SteamworksConsole).
