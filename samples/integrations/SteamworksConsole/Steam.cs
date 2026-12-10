using Backdash;
using Backdash.Steamworks;
using Steamworks;

namespace SteamworksConsole;

/// <summary>
///     Steam setup with Steamworks.NET. Backdash.Steamworks does not initialize Steam: it uses the Steam
///     instance initialized by the game, with whatever Steamworks wrapper it uses.
/// </summary>
public sealed class Steam : IDisposable
{
    public Steam(uint appId)
    {
        // Same effect as a steam_appid.txt file, without depending on the working directory.
        Environment.SetEnvironmentVariable("SteamAppId", appId.ToString());
        Environment.SetEnvironmentVariable("SteamGameId", appId.ToString());

        if (SteamAPI.InitEx(out var error) is not ESteamAPIInitResult.k_ESteamAPIInitResult_OK)
            throw new InvalidOperationException(
                $"Failed to initialize Steam: {error.TrimEnd('.')}. Is the Steam client running and logged in?");
    }

    /// <summary>
    ///     The local Steam user.
    /// </summary>
    public static SteamEndPoint LocalUser => new(SteamUser.GetSteamID().m_SteamID);

    /// <summary>
    ///     Runs the Steam callbacks until cancelled. Steam calls the Backdash session request handler from here.
    /// </summary>
    public static Task RunCallbacks(CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            using PeriodicTimer timer = new(FrameTime.ToDuration(1, 120));
            while (await timer.WaitForNextTickAsync(cancellationToken))
                SteamAPI.RunCallbacks();
        }, cancellationToken);

    /// <summary>
    ///     Waits for the Steam Datagram Relay network, which Steam Networking Messages are routed through.
    /// </summary>
    public static async Task WaitRelayNetwork(CancellationToken cancellationToken)
    {
        SteamNetworkingUtils.InitRelayNetworkAccess();

        using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(100));
        do
        {
            var availability = SteamNetworkingUtils.GetRelayNetworkStatus(out var status);
            switch (availability)
            {
                case ESteamNetworkingAvailability.k_ESteamNetworkingAvailability_Current:
                    Console.WriteLine("Steam network: OK");
                    return;

                case ESteamNetworkingAvailability.k_ESteamNetworkingAvailability_Waiting
                    or ESteamNetworkingAvailability.k_ESteamNetworkingAvailability_Attempting
                    or ESteamNetworkingAvailability.k_ESteamNetworkingAvailability_Retrying:
                    Console.WriteLine($"Steam network: {status.m_debugMsg}");
                    break;

                default:
                    Console.WriteLine($"Steam network: {availability}, retrying...");
                    SteamNetworkingUtils.InitRelayNetworkAccess();
                    break;
            }
        } while (await timer.WaitForNextTickAsync(cancellationToken));
    }

    public static NetcodePlayer ParsePlayer(string value)
    {
        if (value.Equals("local", StringComparison.OrdinalIgnoreCase))
            return NetcodePlayer.CreateLocal();

        if (value.StartsWith("s:", StringComparison.OrdinalIgnoreCase))
            return NetcodePlayer.CreateSpectator(SteamEndPoint.Parse(value[2..]));

        return NetcodePlayer.CreateRemote(SteamEndPoint.Parse(value));
    }

    public static NetcodePlayer[] ParsePlayers(IEnumerable<string> values)
    {
        var players = values.Select(ParsePlayer).ToArray();

        if (players.Count(x => x.IsLocal()) is not 1)
            throw new ArgumentException("There must be exactly one `local` player.");

        if (players.Count(x => !x.IsSpectator()) is not 2)
            throw new ArgumentException("This sample needs exactly two players (plus optional spectators).");

        return players;
    }

    public void Dispose() => SteamAPI.Shutdown();
}
