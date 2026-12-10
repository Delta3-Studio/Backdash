using Backdash.Network.Client;
using Backdash.Options;

namespace Backdash.Steamworks;

/// <summary>
///     Creates <see cref="SteamSocket" /> instances, using the session port as the Steam Networking Messages channel.
/// </summary>
/// <param name="pollInterval">
///     Maximum time to wait between Steam polls when no message is available.
///     Defaults to <see cref="SteamSocket.DefaultPollInterval" />.
/// </param>
public sealed class SteamSocketFactory(TimeSpan? pollInterval = null) : IPeerSocketFactory
{
    /// <inheritdoc />
    public IPeerSocket Create(int port, NetcodeOptions options) => new SteamSocket(port, pollInterval);
}
