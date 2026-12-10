# Lobby and NAT Traversal

To create a remote session, every peer needs the IP address and UDP port of the others (see
[`NetcodePlayer.CreateRemote`](xref:Backdash.NetcodePlayer)). On a LAN, or with ports forwarded, you can type them in.
Over the internet, players are usually behind routers doing NAT and do not know their public endpoint, and their routers
drop unsolicited UDP packets. A **lobby server** solves both problems: it lets players find each other, and it helps
them open a direct UDP path between them with **UDP hole punching**.

Backdash only needs the final endpoints. How you get them is up to you. The repository contains a complete example:

- [`samples/LobbyServer`](https://github.com/Delta3-Studio/Backdash/tree/master/samples/LobbyServer): an ASP.NET
  server with an HTTP API and a UDP listener. It is a git submodule of the
  [Delta3-Studio/LobbyServer](https://github.com/Delta3-Studio/LobbyServer) repository.
- [`samples/SpaceWar.Lobby`](https://github.com/Delta3-Studio/Backdash/tree/master/samples/SpaceWar.Lobby): the SpaceWar
  game with a lobby screen that talks to that server and then starts the match.

> [!NOTE]
> The lobby server is a **sample**. It is not part of the Backdash package, and Backdash does not depend on it. It keeps
> everything in memory, has a minimal token-based identification and is meant to show the technique. Use it as a
> reference for your own matchmaking service, or use a platform service instead.

## Overview

```text
 Client A                       Lobby server                      Client B
    |  POST /{game}/lobby  (HTTP)    |                                 |
    |------------------------------->|  <------------------------------|  POST /{game}/lobby
    |  <- token, peer id, public IP  |                                 |
    |                                |                                 |
    |  UDP: token  (from game port)  |                                 |
    |------------------------------->|  records A's public UDP endpoint|
    |                                |<--------------------------------|  UDP: token
    |  GET /entry/lobby (polling)    |                                 |
    |------------------------------->|  -> players + their endpoints   |
    |                                                                  |
    |  UDP: peer id  ----------------------------------------------->  |  hole punching
    |  <-----------------------------------------------  UDP: peer id  |  (both directions)
    |                                                                  |
    |  PUT /entry/ready              |              PUT /entry/ready   |
    |  lobby ready -> close lobby socket -> build Backdash session on the same port
```

1. Each client enters a lobby over HTTP.
2. Each client sends a UDP packet to the server **from the port the game will use**. The server records the source
   address and port of that packet: that is the client's public UDP endpoint as mapped by its NAT.
3. Clients poll the lobby state and get the endpoints of the other members.
4. Each client sends UDP packets from the game port to every other member. These outgoing packets open the NAT mappings
   (the "holes") that let the other side's packets in.
5. When a client has received packets from every other player, the player can mark itself as ready.
6. When the lobby is ready, each client closes its lobby socket and creates the Backdash session bound to the same
   port, with the endpoints it received.

## The lobby flow

### Entering a lobby

The client (`Services/LobbyHttpClient.cs`) sends `POST /{gameId}/lobby` with the lobby name, the username, the mode
(`Player` or `Spectator`) and its **local endpoint**: its LAN IP address with the configured local port. The `gameId`
route segment separates lobbies of different games on the same server.

This endpoint creates the lobby if it does not exist, and joins it otherwise. The server:

- records the client's public IP address, as seen by the HTTP request (or from a configured header, `ClientIPHeader`,
  when the server runs behind a proxy);
- renames the user if the name is already taken in the lobby (`name`, `name2`, ...);
- turns a player into a spectator when the lobby is full (2 to 4 players);
- refuses the entry when the lobby is already ready (started).

The response contains a secret **token**, a public **peer id** and the client's public IP. The client sends the token in
the `token` header of the next requests.

The server API also has `POST /{gameId}/lobby/enter` (join only), `GET /{gameId}/lobby` (list of open lobbies),
`DELETE /entry` (leave) and `PUT /entry/mode/{mode}`. With the server running, the full API is documented at
`http://localhost:9999/docs`.

### Registering the public UDP endpoint

After entering, the client opens a UDP socket bound to its local port (`Services/LobbyUdpClient.cs`, which uses the
Backdash `UdpSocket` class). This is the same port that the game session will use later, which is what makes the
technique work: the NAT mapping created now is the one the peers will send to.

On every lobby refresh, the client sends its 16-byte token to the server UDP port. The server
(`Domain/Services/UdpListenerService.cs`) looks up the entry by token, replies with `ack`, and stores the source
endpoint of the packet as the peer's `Endpoint`. From then on the peer is reported as `Connected`.

### Polling the lobby

Every 2 seconds the client calls `GET /entry/lobby`. The response lists the players and spectators, each with:

- `Endpoint`: the public UDP endpoint observed by the server;
- `LocalEndpoint`: the LAN endpoint the client reported;
- `Connected` and `Ready` flags;

plus the lobby `Ready` flag and a `SpectatorMapping` (which player hosts which spectators).

Polling also keeps the entry alive: the server removes members that have not been seen for `PurgeTimeout`
(20 seconds by default), and lobbies expire after `LobbyExpiration` without activity (sliding, 1 minute by default).
Both are set in the server `appsettings.json`.

### Hole punching

Every 300 ms, while the lobby is not ready, the client sends its peer id (16 bytes) from the game port to every other
connected member:

```csharp
// SpaceWar.Lobby/Services/LobbyUdpClient.cs (simplified)
foreach (var peer in peers)
    if (peer.Connected && peer.PeerId != user.PeerId)
        await socket.SendToAsync(peerIdBytes, peer.GetEndpointForUser(user), ct);
```

When A sends to B's public endpoint, A's NAT creates a mapping for B's address, so B's packets to A are allowed in. B does
the same, so after a few rounds both sides receive each other's packets. Each client records the peer ids it received
from; the lobby screen shows a player as **Reachable** only after a packet from it has arrived.

> [!NOTE]
> Hole punching usually does not work between two clients behind the **same** NAT, because many routers do not support
> sending to their own public address (hairpinning). That is why each client also reports its `LocalEndpoint`. The
> sample `Peer.GetEndpointForUser` chooses the endpoint:
>
> ```csharp
> public bool InSameNetwork(User user) => LocalEndpoint is not null && Equals(Endpoint.Address, user.IP);
> public IPEndPoint GetEndpointForUser(User user) => InSameNetwork(user) ? LocalEndpoint : Endpoint;
> ```
>
> If the peer's public address is the same as the client's own public address, they are on the same network and the
> LAN endpoint is used.

### Ready

A player can only toggle ready (`PUT /entry/ready`) when all other players are connected and reachable. The server
considers the lobby ready when at least two connected players are ready and every spectator is connected. A ready lobby
no longer accepts entries and is no longer listed.

## Creating the session

When the polled lobby reports `Ready`, the client (`Scenes/LobbyScene.cs`) stops the timers and closes the lobby UDP
socket, which frees the port. Then it builds a remote session bound to the same port:

```csharp
// SpaceWar.Lobby/Scenes/LobbyScene.cs (simplified)
var players = lobbyInfo.Players
    .Select(player =>
        player.PeerId == user.PeerId
            ? NetcodePlayer.CreateLocal()
            : NetcodePlayer.CreateRemote(player.GetEndpointForUser(user)))
    .ToList();

// spectators that the server assigned to this player
if (lobbyInfo.SpectatorMapping.SingleOrDefault(m => m.Host == user.PeerId)
    is { Watchers: { Length: > 0 } spectatorIds })
{
    players.AddRange(lobbyInfo.Spectators
        .Where(s => spectatorIds.Contains(s.PeerId))
        .Select(s => NetcodePlayer.CreateSpectator(s.GetEndpointForUser(user))));
}

var session = RollbackNetcode
    .WithInputType<PlayerInputs>()
    .WithPort(Config.LocalPort) // the port used for hole punching
    .WithInputDelayFrames(2)
    .WithPlayers(players)
    .ForRemote()
    .Build();
```

A spectator builds its session with `.WithPlayerCount(playerCount).ForSpectator(hostEndpoint)`, using the endpoint of
the player that hosts it according to the `SpectatorMapping`.

Things to keep in mind when doing this in your own game:

- **Use the same port.** The session must bind to the port that sent the punching packets
  ([`WithPort`](xref:Backdash.NetcodeSessionBuilder%601.WithPort*)). A new port has no NAT mapping, and the peers do
  not know it.
- **Use the same player order on every client.** All clients take the players in the order returned by the server, so
  player 1 is the same person on every machine. Only the entry of the local client differs (local instead of remote).
- **Start soon.** NAT mappings for UDP expire after some idle time. The sample creates the session right after the
  lobby is ready, and the session's own synchronization traffic then keeps the path open.

From here on it is a normal Backdash session: set the handler, call `Start`, and run the game loop (the sample does it
in `Scenes/BattleSessionScene.cs`). See [Engine Integration](engine_integration.md).

## When hole punching fails

Hole punching does not work on every network. It often fails when one of the peers is behind a symmetric NAT (common in
mobile and carrier-grade NAT), or behind a firewall that blocks UDP. In the sample, this shows up as a player that stays
**Connected** but never becomes **Reachable**, so nobody can start. If you create the session anyway, the connection
fails during synchronization, which is reported through
[`OnPeerEvent`](xref:Backdash.INetcodeSessionHandler.OnPeerEvent*) with
[`PeerEvent.SynchronizationFailure`](xref:Backdash.PeerEvent) (see [Connection Events](connection_events.md)).

Your options:

- **Relay the traffic.** Send the packets through a server that both peers can reach. Backdash sends through an
  [`IPeerSocket`](xref:Backdash.Network.Client.IPeerSocket) that you can replace (see
  [Custom Transport](custom_transport.md)), so the session can run on top of a relay. Check [Plugins](plugins.md) for
  relay-based options, such as Steam.
- **Port forwarding.** A player who forwards the game UDP port on their router is reachable directly.
- **Give feedback.** Detect the failure early (as the lobby screen does) and tell the players, instead of letting the
  session time out.

## Running the samples locally

### Server

You need the [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download). The server is a git submodule, so fetch it
first:

```bash
git submodule update --init --recursive
```

Then run it from `samples/LobbyServer/src/LobbyServer`:

```bash
dotnet run
```

Or with Docker, from the same directory:

```bash
docker compose up
```

| Port   | Protocol | Use                                                                  |
|--------|----------|----------------------------------------------------------------------|
| `9999` | HTTP     | Lobby API. The API docs (Swagger) are at `http://localhost:9999/docs` |
| `8888` | UDP      | Endpoint registration (`UdpPort` in `appsettings.json`)              |

### Clients

The client reads `samples/SpaceWar.Lobby/appsettings.json`:

```json
{
    "LobbyName": "spacewar",
    "GameId": 0,
    "LocalPort": 9000,
    "ServerUrl": "https://lobby-server.fly.dev",
    "ServerUdpPort": 8888
}
```

> [!WARNING]
> The default `ServerUrl` points to a hosted instance of the sample server, which may not be available. To use your
> local server, pass `-ServerUrl http://localhost:9999`.

Every setting can be overridden on the command line (`-LocalPort`, `-ServerUrl`, `-ServerUdpPort`, `-Username`,
`-GameId`). Each client on the same machine needs a different `-LocalPort`. For example, in two terminals:

```bash
dotnet run --project samples/SpaceWar.Lobby -- -LocalPort 9000 -ServerUrl http://localhost:9999
dotnet run --project samples/SpaceWar.Lobby -- -LocalPort 9001 -ServerUrl http://localhost:9999
```

In each window, confirm the lobby name and the username with **Enter**, choose **Play** or **Spectate**, and once the
other player shows as reachable press **Enter** to get ready.

There are also helper scripts in
[`samples/SpaceWar.Lobby/scripts`](https://github.com/Delta3-Studio/Backdash/tree/master/samples/SpaceWar.Lobby/scripts)
(`windows/*.cmd` and `linux/*.sh`) that build the client in Release, start the local server (`start_server`) and open 2
to 6 clients (`start_2peers` ... `start_6peers`). For JetBrains Rider, `samples/.run` contains the run configurations
`SpaceWar.Lobby (local 9100)` and `SpaceWar.Lobby (local 9101)`, which use the local server with `-GameId 99`.

## See also

- [Engine Integration](engine_integration.md)
- [Connection Events](connection_events.md)
- [Custom Transport](custom_transport.md)
- [Plugins](plugins.md)
- [Network Testing](network_testing.md)
