// The EOS SDK must be called from a single thread: this sample runs everything on the main thread, without awaits
#pragma warning disable S6966

using Backdash;
using Backdash.EOS;
using EosConsole;

// Credentials of your EOS product, from the Epic Developer Portal
// (Your product > Product Settings > SDK Download & Credentials). See README.md
EosCredentials credentials = new()
{
    ProductId = "",
    SandboxId = "",
    DeploymentId = "",
    ClientId = "",
    ClientSecret = "",
};

if (credentials.IsEmpty)
{
    Console.Error.WriteLine("Fill the EOS credentials in Program.cs (see README.md).");
    return 1;
}

AppArgs appArgs;
try
{
    appArgs = AppArgs.Parse(args);
}
catch (ArgumentException e)
{
    Console.Error.WriteLine(e.Message);
    Console.Error.WriteLine(AppArgs.Usage);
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

// Create the EOS platform and log in with your EOS wrapper (here the official C# SDK).
// Everything EOS runs on this (main) thread: the EOS ticks and the session frames.
Eos eos;
try
{
    eos = new(credentials);
}
catch (Exception e) when (e is DllNotFoundException or InvalidOperationException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

using var eosScope = eos;
try
{
    var userId = appArgs.DevAuth is var (host, credential)
        ? eos.LoginWithDevAuthTool(host, credential, cts.Token)
        : eos.LoginWithDeviceId(appArgs.Name, cts.Token);

    Console.WriteLine($"Your Product User ID: {userId}");
}
catch (Exception e) when (e is InvalidOperationException or TimeoutException or OperationCanceledException)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

if (appArgs.Mode is AppMode.WhoAmI)
    return 0;

// Configure and create the netcode session
var session = CreateNetcodeSession();

// Create the actual game logic / netcode handler: it ticks EOS on every frame
Game game = new(session, eos.Tick, cts);

// set the session callbacks (like save state, load state, network events, etc..)
session.SetHandler(game);

// start background worker, like network IO, async messaging
session.Start(cts.Token);

// game loop on this thread
game.Run(cts.Token);

// finishing the session (closes the EOS connections, on this thread)
session.Dispose();
session.WaitUntilFinish().AsTask().Wait(TimeSpan.FromSeconds(5));

return 0;

INetcodeSession<GameInput> CreateNetcodeSession()
{
    var localUser = eos.LocalUser!.ToString();

    var builder = RollbackNetcode
        .WithInputType<GameInput>()
        .WithPlayerCount(2)
        // The port is the EOS P2P channel: it must be the same on every peer
        .WithPort(appArgs.Channel)
        .WithInputDelayFrames(2)
        .WithInitialRandomSeed(42)
        .WithLogLevel(LogLevel.Information)
        .WithPackageStats()
        // Use EOS P2P instead of UDP sockets
        .UseEpicOnlineServices(eos.Platform.InnerHandle, localUser);

    if (appArgs.Mode is AppMode.Spectate)
        return builder
            .WithFileLogWriter($"logs/log_spectator_{localUser}.log", append: false)
            .ForSpectator(EosEndPoint.Parse(appArgs.Endpoints[0]))
            .Build();

    return builder
        .WithFileLogWriter($"logs/log_player_{localUser}.log", append: false)
        .WithPlayers(appArgs.ParsePlayers())
        .ForRemote()
        .Build();
}
