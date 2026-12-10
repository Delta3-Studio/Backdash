using Backdash;
using Backdash.EOS;

namespace EosConsole;

/// <summary>
///     Command line arguments.
/// </summary>
/// <remarks>
///     A player is <c>local</c> or a Product User ID. A spectator is a Product User ID prefixed with <c>s:</c>.
/// </remarks>
public sealed class AppArgs
{
    public const int DefaultChannel = 1;

    public required AppMode Mode { get; init; }

    /// <summary>
    ///     Players (for <see cref="AppMode.Play" />) or the host (for <see cref="AppMode.Spectate" />).
    /// </summary>
    public required IReadOnlyList<string> Endpoints { get; init; }

    /// <summary>
    ///     EOS P2P channel (0 to 255), used as the session port. Must be the same on every peer.
    /// </summary>
    public int Channel { get; init; } = DefaultChannel;

    /// <summary>
    ///     Name shown for the Device ID users.
    /// </summary>
    public string Name { get; init; } = Environment.UserName;

    /// <summary>
    ///     Developer Authentication Tool host and credential name, instead of a Device ID login.
    /// </summary>
    public (string Host, string Credential)? DevAuth { get; init; }

    public const string Usage =
        """
        Usage:
          EosConsole play <player1> <player2> [s:<spectator> ...] [options]
          EosConsole spectate <host> [options]
          EosConsole whoami [options]

        A player is `local` or a Product User ID (e.g. `0002aeeb5b2d4388a3752dd6d31222ec`).

        Options:
          --channel N                 EOS P2P channel (0 to 255), the same on every peer. Default: 1
          --name NAME                 Display name of the Device ID user. Default: the OS user name
          --dev-auth HOST CREDENTIAL  Log in with the Developer Authentication Tool (e.g. localhost:6547 Player1)
                                      instead of a Device ID: needed to run two players on the same machine

        Examples:
          EosConsole whoami                                         # shows your Product User ID
          EosConsole play local 0002aeeb5b2d4388a3752dd6d31222ec    # you are player 1
          EosConsole play 0002aeeb5b2d4388a3752dd6d31222ec local    # you are player 2
        """;

    public static AppArgs Parse(string[] args)
    {
        List<string> positional = [];
        var channel = DefaultChannel;
        var name = Environment.UserName;
        (string, string)? devAuth = null;
        Queue<string> queue = new(args);

        while (queue.TryDequeue(out var arg))
        {
            switch (arg)
            {
                case "--channel" when queue.TryDequeue(out var value) && int.TryParse(value, out var number)
                                                                      && number is >= 0 and <= 255:
                    channel = number;
                    break;
                case "--name" when queue.TryDequeue(out var value):
                    name = value;
                    break;
                case "--dev-auth" when queue.TryDequeue(out var host) && queue.TryDequeue(out var credential):
                    devAuth = (host, credential);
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
            Name = name,
            DevAuth = devAuth,
        };
    }

    public static NetcodePlayer ParsePlayer(string value)
    {
        if (value.Equals("local", StringComparison.OrdinalIgnoreCase))
            return NetcodePlayer.CreateLocal();

        if (value.StartsWith("s:", StringComparison.OrdinalIgnoreCase))
            return NetcodePlayer.CreateSpectator(EosEndPoint.Parse(value[2..]));

        return NetcodePlayer.CreateRemote(EosEndPoint.Parse(value));
    }

    public NetcodePlayer[] ParsePlayers()
    {
        var players = Endpoints.Select(ParsePlayer).ToArray();

        if (players.Count(x => x.IsLocal()) is not 1)
            throw new ArgumentException("There must be exactly one `local` player.");

        if (players.Count(x => !x.IsSpectator()) is not 2)
            throw new ArgumentException("This sample needs exactly two players (plus optional spectators).");

        return players;
    }
}

public enum AppMode
{
    Play,
    Spectate,
    WhoAmI,
}
