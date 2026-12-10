# SteamworksConsole

The console game sample, played over Steam with
[Backdash.Steamworks](../../../src/Backdash.Steamworks). Steam is initialized with
[Steamworks.NET](https://github.com/rlabrecque/Steamworks.NET), to show that Backdash.Steamworks works next to
the Steamworks wrapper the game already uses.

## Requirements

- Two machines (or two Steam accounts), each with the Steam client running and logged in.
- 64-bit Windows, Linux or macOS.

The sample uses the Steamworks test app `480` (Spacewar), which every Steam account can use. The Steamworks SDK
redistributable for your OS (in [SteamSdk](SteamSdk)) is copied next to the executable on build.

## Running

On each machine, find your Steam ID:

```sh
dotnet run --project samples/integrations/SteamworksConsole -- whoami
```

Then start the game on both machines, listing the players in the same order everywhere. `local` is the player on
this machine:

```sh
# machine of player 1
dotnet run --project samples/integrations/SteamworksConsole -- play local <steam id of player 2>

# machine of player 2
dotnet run --project samples/integrations/SteamworksConsole -- play <steam id of player 1> local
```

Move with the arrow keys (or `WASD`) and catch the target. Hold `space` to force a delay (to see the rollbacks),
press `esc` to disconnect and `ctrl+c` to quit.

### Spectators

The host lists the spectator with an `s:` prefix, and the spectator points to the host:

```sh
# player 1 (host of the spectator)
dotnet run --project samples/integrations/SteamworksConsole -- play local <player 2> s:<spectator>

# spectator
dotnet run --project samples/integrations/SteamworksConsole -- spectate <player 1>
```

### Options

| Option         | Default | Description                                                              |
|----------------|---------|--------------------------------------------------------------------------|
| `--channel N`  | `1`     | Steam Networking Messages channel (the session port). Same on every peer. |
| `--app-id N`   | `480`   | Steam App ID used to initialize Steam.                                    |

## Troubleshooting

- **`Failed to initialize Steam`**: the Steam client is not running or not logged in.
- **Stuck on `Steam network: ...`**: the Steam relay network is still starting; it takes a few seconds the
  first time.
- **Players never connect**: check that both use the same `--channel` and list each other with the right Steam IDs.
  The logs are written to `logs/`.
