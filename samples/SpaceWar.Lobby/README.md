# SpaceWar – NetCode Sample with online Lobby

This shows a basic example of NAT traversal using [UDP hole punching](https://en.wikipedia.org/wiki/UDP_hole_punching)

# How does it work?

This enables a P2P connection over the internet, this is possible using
a [middle server](https://github.com/Delta3-Studio/LobbyServer)
which all clients know.
The server catches the IP address and port of a client and sends it to the others.

The current server runs almost as a simple HTTP with JSON responses. It keeps the lobby info with a sliding expiration
cache.

When a client enters the lobby, the server responds with a token of type `Guid`/`UUID`. It is used a very
basic `Authentication` mechanism.

The client uses HTTP pooling to get updated information on each lobby member/peer.

When logged in, every client needs to send a `UDP` package with their token to the server. The server uses the package
header metadata
to keep track of their `IP` and open `Port`.

> ⚠️ UDP Hole punching usually **does not** work with clients behind the same NAT. To mitigate this, the server
> also tracks the local IP and port on each client to check if the peer is on the same network.

## Controls

- **Arrows**: Move
- **Left Control**: Fire
- **Enter**: Missile

## Running

### Server

**Preparing The server:**

Ensure the server submodule is updated in
the [server directory](https://github.com/Delta3-Studio/Backdash/tree/master/samples/LobbyServer)

```bash
git submodule update --init --recursive
git submodule update --recursive --remote
```

> [!TIP]
> 💡 You can also clone the [**LobbyServer Repository**](https://github.com/Delta3-Studio/LobbyServer) directly

To start the server, from the `samples/LobbyServer` directory run:

```bash
dotnet run --project src/LobbyServer
```

- Default **HTTP**: `9999`
- Default **UDP** : `8888`

> [!TIP]
> 💡 Check the `API` docs at http://localhost:9999/docs

### Clients

On `SpaceWar.Lobby` project directory run

```bash
dotnet run .
```

The default client configuration is defined in this [JSON file](appsettings.json):

```json
{
    "LobbyName": "spacewar",
    "GameId": 0,
    "LocalPort": 9000,
    "ServerUrl": "https://lobby-server.fly.dev",
    "ServerUdpPort": 8888
}
```

You can override the default port via command args:

```sh
dotnet run . -LocalPort 9001
```

> [!TIP]
> 💡useful for starting clients in different ports


You can also override the server URL and UDP Port configs:

```bash
dotnet run . -ServerUrl "http://localhost:9999" -ServerUdpPort 8888
```

Check the [scripts directory](https://github.com/Delta3-Studio/Backdash/tree/master/samples/SpaceWar.Lobby/scripts)
to run local instances of the server and clients.

> ⚠️ The default-configured server is a remote server. To connect to localhost server
> run: `dotnet run . -ServerUrl "http://localhost:9999"`

