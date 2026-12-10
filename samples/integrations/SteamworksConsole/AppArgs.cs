namespace SteamworksConsole;

/// <summary>
///     Command line arguments.
/// </summary>
/// <remarks>
///     A player is <c>local</c> or a Steam ID: <c>76561198000000000</c> or <c>steamid:76561198000000000</c>.
///     A spectator is a Steam ID prefixed with <c>s:</c>.
/// </remarks>
public sealed class AppArgs
{
    public const int DefaultChannel = 1;
    public const uint SpacewarAppId = 480;

    public required AppMode Mode { get; init; }

    /// <summary>
    ///     Players (for <see cref="AppMode.Play" />) or the host (for <see cref="AppMode.Spectate" />).
    /// </summary>
    public required IReadOnlyList<string> Endpoints { get; init; }

    /// <summary>
    ///     Steam Networking Messages channel, used as the session port. Must be the same on every peer.
    /// </summary>
    public int Channel { get; init; } = DefaultChannel;

    /// <summary>
    ///     Steam App ID. Defaults to 480 (Spacewar), the Steamworks test app every Steam account can use.
    /// </summary>
    public uint AppId { get; init; } = SpacewarAppId;

    public const string Usage =
        """
        Usage:
          SteamworksConsole play <player1> <player2> [s:<spectator> ...] [--channel N] [--app-id N]
          SteamworksConsole spectate <host> [--channel N] [--app-id N]
          SteamworksConsole whoami [--app-id N]

        A player is `local` or a Steam ID (`76561198000000000` or `steamid:76561198000000000`).

        Examples:
          SteamworksConsole play local 76561198000000002      # you are player 1
          SteamworksConsole play 76561198000000001 local      # you are player 2
          SteamworksConsole spectate 76561198000000001        # watch player 1 (who must list you as s:<you>)
        """;

    public static AppArgs Parse(string[] args)
    {
        List<string> positional = [];
        var channel = DefaultChannel;
        var appId = SpacewarAppId;
        Queue<string> queue = new(args);

        while (queue.TryDequeue(out var arg))
        {
            switch (arg)
            {
                case "--channel" when queue.TryDequeue(out var value) && int.TryParse(value, out var number)
                                                                      && number > 0:
                    channel = number;
                    break;
                case "--app-id" when queue.TryDequeue(out var value) && uint.TryParse(value, out var number):
                    appId = number;
                    break;
                case var option when option.StartsWith("--", StringComparison.Ordinal):
                    throw new ArgumentException($"Invalid option: {option}");
                default:
                    positional.Add(arg);
                    break;
            }
        }

        var mode = positional switch
        {
            ["play", _, _, ..] => AppMode.Play,
            ["spectate", _] => AppMode.Spectate,
            ["whoami"] => AppMode.WhoAmI,
            _ => throw new ArgumentException("Invalid arguments."),
        };

        return new()
        {
            Mode = mode,
            Endpoints = positional[1..],
            Channel = channel,
            AppId = appId,
        };
    }
}

public enum AppMode
{
    Play,
    Spectate,
    WhoAmI,
}
