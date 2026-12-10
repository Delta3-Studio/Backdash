namespace Backdash.EOS;

/// <summary>
///     <see cref="NetcodeSessionBuilder{TInput}" /> extensions for Epic Online Services.
/// </summary>
public static class EosBuilderExtensions
{
    /// <summary>
    ///     Uses the <a href="https://dev.epicgames.com/docs/game-services/p-2-p">EOS P2P interface</a>
    ///     instead of UDP sockets.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The game creates the EOS platform and logs the user in (EOS Connect) with the EOS wrapper of its choice,
    ///         and keeps ticking the platform during the session.
    ///     </para>
    ///     <para>
    ///         The packets are exchanged with EOS when the game calls <see cref="INetcodeSession.BeginFrame" /> and
    ///         <see cref="INetcodeSession.AdvanceFrame" />: call them on the thread that ticks the EOS platform.
    ///     </para>
    ///     <para>
    ///         The session port (<c>WithPort</c>) is used as the EOS P2P channel: set it explicitly to the same value,
    ///         from 0 to 255, on every peer. Use <see cref="EosEndPoint" /> for the remote players and spectators.
    ///     </para>
    /// </remarks>
    /// <param name="builder">Session builder.</param>
    /// <param name="platformHandle">
    ///     The EOS platform handle (<c>EOS_HPlatform</c>), e.g. <c>PlatformInterface.InnerHandle</c> with the
    ///     official C# SDK.
    /// </param>
    /// <param name="localProductUserId">The Product User ID of the local user, logged in with EOS Connect.</param>
    /// <param name="options">Transport options.</param>
    public static NetcodeSessionBuilder<TInput> UseEpicOnlineServices<TInput>(
        this NetcodeSessionBuilder<TInput> builder,
        nint platformHandle,
        string localProductUserId,
        EosP2POptions? options = null)
        where TInput : unmanaged
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.UseEpicOnlineServices(new EosP2PTransport(platformHandle, localProductUserId, options));
    }

    /// <summary>
    ///     Uses an <see cref="EosP2PTransport" /> instead of UDP sockets.
    /// </summary>
    /// <inheritdoc cref="UseEpicOnlineServices{TInput}(NetcodeSessionBuilder{TInput}, nint, string, EosP2POptions?)" />
    public static NetcodeSessionBuilder<TInput> UseEpicOnlineServices<TInput>(
        this NetcodeSessionBuilder<TInput> builder,
        EosP2PTransport transport)
        where TInput : unmanaged
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(transport);

        return builder
            .WithSocketFactory(transport)
            .ConfigureProtocol(protocol => protocol.ReceiveSocketAddressSize = EosEndPoint.SocketAddressSize)
            .UsePlugin(transport);
    }
}
