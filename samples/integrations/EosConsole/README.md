# EosConsole

The console game sample, played over [Epic Online Services](https://dev.epicgames.com/docs) P2P with
[Backdash.EOS](../../../src/Backdash.EOS). EOS is set up with the official EOS C# SDK, to show that Backdash.EOS works
next to the EOS wrapper the game already uses.

The whole sample runs on the main thread: the EOS SDK must be called from the thread that ticks the platform, and
Backdash.EOS exchanges the packets with EOS on the session frames (`BeginFrame`, `AdvanceFrame`), and on
`session.Pump()` while the game waits without advancing frames (see `Game.TimeSync`).

## Requirements

- 64-bit Windows, Linux or macOS.
- An EOS product, created for free in the [Epic Developer Portal](https://dev.epicgames.com/portal).
- The EOS C# SDK, downloaded from the Developer Portal (it can't be redistributed).

### Setup

1. **SDK**: download the EOS C# SDK and copy its `SDK` folder (with the `Bin` and `Source` folders) to this folder,
   renamed to `EosSdk`. It is ignored by git. Without it, the sample only prints these instructions.
2. **Client**: in the Developer Portal, go to *Product Settings > Clients* and create a client with a policy that
   allows *Connect* (the *Peer2Peer* policy works). Note its Client ID and Client Secret.
3. **Credentials**: fill the `credentials` variable at the top of [Program.cs](Program.cs) with the Product ID,
   Sandbox ID, Deployment ID, Client ID and Client Secret, from *Product Settings > SDK Download & Credentials*.

## Running

On each machine, find your Product User ID:

```sh
dotnet run --project samples/integrations/EosConsole -- whoami
```

Then start the game on both machines, listing the players in the same order everywhere. `local` is the player on
this machine:

```sh
# machine of player 1
dotnet run --project samples/integrations/EosConsole -- play local <product user id of player 2>

# machine of player 2
dotnet run --project samples/integrations/EosConsole -- play <product user id of player 1> local
```

Move with the arrow keys (or `WASD`) and catch the target. Hold `space` to force a delay (to see the rollbacks),
press `esc` to disconnect and `ctrl+c` to quit.

### Two players on the same machine

By default, the sample logs in with an anonymous **Device ID**, which is the same for every process of an OS user:
two instances on the same machine would be the same user. To play on one machine, log in each instance with a
different Epic account of the
[Developer Authentication Tool](https://dev.epicgames.com/docs/epic-account-services/developer-authentication-tool)
(in the `Tools` folder of the SDK):

1. In the Developer Portal, create an *Application* for the product (*Epic Account Services*), linked to the client,
   with the *Basic Profile* permission.
2. Run the Developer Authentication Tool (e.g. on port `6547`) and log in two Epic accounts, as `Player1` and
   `Player2`.
3. Pass `--dev-auth <host> <credential name>` to each instance:

```sh
dotnet run --project samples/integrations/EosConsole -- whoami --dev-auth localhost:6547 Player1
dotnet run --project samples/integrations/EosConsole -- whoami --dev-auth localhost:6547 Player2

dotnet run --project samples/integrations/EosConsole -- play local <player 2> --dev-auth localhost:6547 Player1
dotnet run --project samples/integrations/EosConsole -- play <player 1> local --dev-auth localhost:6547 Player2
```

### Spectators

The host lists the spectator with an `s:` prefix, and the spectator points to the host:

```sh
# player 1 (host of the spectator)
dotnet run --project samples/integrations/EosConsole -- play local <player 2> s:<spectator>

# spectator
dotnet run --project samples/integrations/EosConsole -- spectate <player 1>
```

### Options

| Option                        | Default          | Description                                                  |
|-------------------------------|------------------|--------------------------------------------------------------|
| `--channel N`                 | `1`              | EOS P2P channel (0 to 255), the session port. Same on every peer. |
| `--name NAME`                 | the OS user name | Display name of the Device ID user.                          |
| `--dev-auth HOST CREDENTIAL`  |                  | Log in with the Developer Authentication Tool.               |

## Troubleshooting

- **`The EOS C# SDK was not found`**: copy the SDK to `EosSdk` (see [Setup](#setup)).
- **`Unable to load DLL 'EOSSDK-Win64-Shipping.dll'`**: the `EosSdk/Bin` folder is missing the native library.
- **`Failed to create the EOS platform`** or **`Failed to log in`**: check the credentials in `Program.cs` and the
  client policy. The EOS logs are written to the trace output.
- **Players never connect**: check that both use the same `--channel` and list each other with the right Product User
  IDs. The logs are written to `logs/`.
