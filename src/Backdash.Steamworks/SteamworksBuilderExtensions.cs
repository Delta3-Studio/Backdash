namespace Backdash.Steamworks;

/// <summary>
///     <see cref="NetcodeSessionBuilder{TInput}" /> extensions for Steam networking.
/// </summary>
public static class SteamworksBuilderExtensions
{
    /// <summary>
    ///     Uses <a href="https://partner.steamgames.com/doc/api/ISteamNetworkingMessages">Steam Networking Messages</a>
    ///     instead of UDP sockets.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The Steam API must be initialized by the game (with any Steamworks wrapper) before the session starts,
    ///         and the Steam callbacks must keep running during the session.
    ///     </para>
    ///     <para>
    ///         The session port (<c>WithPort</c>) is used as the Steam Networking Messages channel, and must be
    ///         set explicitly to the same value on every peer (port <c>0</c> would pick a random value).
    ///         Use <see cref="SteamEndPoint" /> for the remote players and spectators.
    ///     </para>
    /// </remarks>
    /// <param name="builder">Session builder.</param>
    /// <param name="autoAcceptSessions">
    ///     Whether to accept the Steam session requests from the session endpoints automatically.
    ///     See <see cref="SteamSessionPlugin" />.
    /// </param>
    /// <param name="pollInterval">
    ///     Maximum time to wait between Steam polls when no message is available.
    ///     Defaults to <see cref="SteamSocket.DefaultPollInterval" />.
    /// </param>
    public static NetcodeSessionBuilder<TInput> UseSteamworks<TInput>(
        this NetcodeSessionBuilder<TInput> builder,
        bool autoAcceptSessions = true,
        TimeSpan? pollInterval = null)
        where TInput : unmanaged
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder
            .WithSocketFactory(new SteamSocketFactory(pollInterval))
            .ConfigureProtocol(protocol => protocol.ReceiveSocketAddressSize = SteamEndPoint.SocketAddressSize)
            .UsePlugin(new SteamSessionPlugin(autoAcceptSessions));
    }
}
