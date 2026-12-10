// ReSharper disable AccessToDisposedClosure

using Backdash;
using Backdash.Steamworks;
using SteamworksConsole;

AppArgs appArgs;
try
{
    appArgs = AppArgs.Parse(args);
}
catch (ArgumentException e)
{
    await Console.Error.WriteLineAsync(e.Message);
    await Console.Error.WriteLineAsync(AppArgs.Usage);
    return 1;
}

using CancellationTokenSource cts = new();

// Stops the game with ctrl+c
Console.CancelKeyPress += (_, eventArgs) =>
{
    if (cts.IsCancellationRequested) return;
    eventArgs.Cancel = true;
    cts.Cancel();
    Console.WriteLine("Stopping...");
};

// Initialize Steam with your Steamworks wrapper (here Steamworks.NET): the Steam client must be running
Steam steam;
try
{
    steam = new(appArgs.AppId);
}
catch (InvalidOperationException e)
{
    await Console.Error.WriteLineAsync(e.Message);
    return 1;
}

using var steamScope = steam;
var localUser = Steam.LocalUser;
Console.WriteLine($"Your Steam ID: {localUser.SteamId}");

if (appArgs.Mode is AppMode.WhoAmI)
    return 0;

// Steam callbacks (including the session requests handled by Backdash.Steamworks) run in RunCallbacks
var callbacks = Steam.RunCallbacks(cts.Token);
await Steam.WaitRelayNetwork(cts.Token);

// Configure and create the netcode session
var session = CreateNetcodeSession();

// Create the actual game logic / netcode handler
Game game = new(session, cts);

// set the session callbacks (like save state, load state, network events, etc..)
session.SetHandler(game);

// start background worker, like network IO, async messaging
session.Start(cts.Token);

// timer based game loop
await game.Run(cts.Token);

// finishing the session
session.Dispose();
await session.WaitUntilFinish();
await cts.CancelAsync();
await callbacks.ContinueWith(_ => { }, TaskScheduler.Default);

return 0;

INetcodeSession<GameInput> CreateNetcodeSession()
{
    var builder = RollbackNetcode
        .WithInputType<GameInput>()
        .WithPlayerCount(2)
        // The port is the Steam Networking Messages channel: it must be the same on every peer
        .WithPort(appArgs.Channel)
        .WithInputDelayFrames(2)
        .WithInitialRandomSeed(42)
        .WithLogLevel(LogLevel.Information)
        .WithPackageStats()
        // Use Steam Networking Messages instead of UDP sockets
        .UseSteamworks();

    if (appArgs.Mode is AppMode.Spectate)
        return builder
            .WithFileLogWriter($"logs/log_spectator_{localUser.SteamId}.log", append: false)
            .ForSpectator(SteamEndPoint.Parse(appArgs.Endpoints[0]))
            .Build();

    return builder
        .WithFileLogWriter($"logs/log_player_{localUser.SteamId}.log", append: false)
        .WithPlayers(Steam.ParsePlayers(appArgs.Endpoints))
        .ForRemote()
        .Build();
}
