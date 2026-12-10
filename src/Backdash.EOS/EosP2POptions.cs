namespace Backdash.EOS;

/// <summary>
///     Options of <see cref="EosP2PTransport" />.
/// </summary>
public sealed record EosP2POptions
{
    /// <summary>
    ///     Name of the EOS P2P socket used by the session: 1 to 32 letters or digits. Defaults to <c>Backdash</c>.
    ///     It must be the same on every peer.
    /// </summary>
    public string SocketName { get; init; } = "Backdash";

    /// <summary>
    ///     Whether to accept the incoming connection requests from the session endpoints automatically.
    ///     Defaults to <see langword="true" />.
    /// </summary>
    /// <remarks>
    ///     Sending a packet to a peer also accepts its connection, so the game may handle the requests itself.
    /// </remarks>
    public bool AutoAcceptConnections { get; init; } = true;

    /// <summary>
    ///     Maximum number of packets read from EOS on each pump. Defaults to 256.
    /// </summary>
    public int MaxPacketsPerPump { get; init; } = 256;

    /// <summary>
    ///     Whether EOS may queue the packets sent before the connection is open, instead of dropping them.
    ///     Defaults to <see langword="true" />.
    /// </summary>
    public bool AllowDelayedDelivery { get; init; } = true;

    /// <summary>
    ///     Capacity of the send and receive queues between the session and EOS. Defaults to 256.
    /// </summary>
    public int QueueCapacity { get; init; } = 256;

    internal void Validate()
    {
        if (SocketName is not { Length: > 0 and <= 32 } || !SocketName.All(char.IsAsciiLetterOrDigit))
            throw new InvalidOperationException(
                $"Invalid {nameof(SocketName)}: '{SocketName}'. Use 1 to 32 letters or digits.");

        if (MaxPacketsPerPump <= 0)
            throw new InvalidOperationException($"{nameof(MaxPacketsPerPump)} must be positive: {MaxPacketsPerPump}");

        if (QueueCapacity <= 0)
            throw new InvalidOperationException($"{nameof(QueueCapacity)} must be positive: {QueueCapacity}");
    }
}
