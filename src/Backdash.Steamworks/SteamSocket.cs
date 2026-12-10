using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Backdash.Network.Client;
using Backdash.Steamworks.Native;

namespace Backdash.Steamworks;

/// <summary>
///     <see cref="IPeerSocket" /> over
///     <a href="https://partner.steamgames.com/doc/api/ISteamNetworkingMessages">Steam Networking Messages</a>.
/// </summary>
/// <remarks>
///     <para>
///         The socket port is the Steam Networking Messages channel: every peer must use the same value.
///     </para>
///     <para>
///         Steam Networking Messages has no awaitable receive, so this socket polls Steam.
///         The session wakes the receiver on every frame through <see cref="Update" />, and the receiver
///         also polls on its own every <see cref="PollInterval" />, so it never busy-waits.
///     </para>
/// </remarks>
public sealed class SteamSocket : IPeerSocket
{
    /// <summary>
    ///     Default value of <see cref="PollInterval" />.
    /// </summary>
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(1);

    const SteamSendFlags SendFlags = SteamSendFlags.UnreliableNoNagle | SteamSendFlags.AutoRestartBrokenSession;

    readonly ISteamMessagesApi steam;

    // Not disposed on purpose: a receive may still be waiting on it while the socket is being disposed.
    // SemaphoreSlim only holds unmanaged resources when AvailableWaitHandle is used.
    readonly SemaphoreSlim receiveSignal = new(0, 1);

    long droppedReceivedMessages;
    long droppedSentMessages;
    volatile bool closed;

    /// <summary>
    ///     Initializes a new instance of the <see cref="SteamSocket" /> class.
    ///     The Steam API must already be initialized.
    /// </summary>
    /// <param name="channel">Steam Networking Messages channel. Must be the same on every peer.</param>
    /// <param name="pollInterval">
    ///     Maximum time to wait between Steam polls when no message is available.
    ///     Defaults to <see cref="DefaultPollInterval" />.
    /// </param>
    /// <exception cref="InvalidOperationException">Steam is not initialized.</exception>
    /// <exception cref="DllNotFoundException">The Steam API native library was not found.</exception>
    public SteamSocket(int channel, TimeSpan? pollInterval = null)
        : this(channel, SteamMessagesApi.GetUser(), pollInterval) { }

    internal SteamSocket(int channel, ISteamMessagesApi steam, TimeSpan? pollInterval = null)
    {
        ArgumentNullException.ThrowIfNull(steam);
        ArgumentOutOfRangeException.ThrowIfNegative(channel);

        var interval = pollInterval ?? DefaultPollInterval;
        if (interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(pollInterval), interval, "Poll interval must be positive.");

        Port = channel;
        this.steam = steam;
        PollInterval = interval;
    }

    /// <summary>
    ///     The Steam Networking Messages channel.
    /// </summary>
    public int Port { get; }

    /// <inheritdoc />
    public AddressFamily AddressFamily => AddressFamily.Unspecified;

    /// <summary>
    ///     Maximum time to wait between Steam polls when no message is available.
    /// </summary>
    public TimeSpan PollInterval { get; }

    /// <summary>
    ///     Number of received messages that were dropped: too big for the receive buffer,
    ///     or not sent by a Steam user.
    /// </summary>
    public long DroppedReceivedMessages => Interlocked.Read(ref droppedReceivedMessages);

    /// <summary>
    ///     Number of messages that Steam refused to send for a transient reason
    ///     (no connection yet, send queue full, etc.), and were dropped like a lost UDP datagram.
    /// </summary>
    public long DroppedSentMessages => Interlocked.Read(ref droppedSentMessages);

    /// <summary>
    ///     Receives a message into the buffer, and writes the sender in <paramref name="address" />.
    /// </summary>
    /// <param name="buffer">The buffer for the received data.</param>
    /// <param name="address">
    ///     Updated with the sender address. Must be at least <see cref="SteamEndPoint.SocketAddressSize" /> bytes.
    /// </param>
    /// <param name="cancellationToken">Cancellation token to cancel the operation.</param>
    /// <returns>The number of bytes received.</returns>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> ReceiveFromAsync(
        Memory<byte> buffer, SocketAddress address, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);
        SpinWait spin = default;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (TryReceive(buffer.Span, address, out var size))
                return size;

            // Spin briefly first: a message is likely to arrive soon while the game is running.
            if (!spin.NextSpinWillYield)
            {
                spin.SpinOnce();
                continue;
            }

            // Then wait to be woken by Update() (once per frame) or by the poll interval.
            await receiveSignal.WaitAsync(PollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    ///     Receives a message into the buffer, returning the <see cref="SteamEndPoint" /> of the sender.
    /// </summary>
    public async ValueTask<SocketReceiveFromResult> ReceiveAsync(
        Memory<byte> buffer, CancellationToken cancellationToken)
    {
        SocketAddress address = new(AddressFamily.Unspecified, SteamEndPoint.SocketAddressSize);
        var size = await ReceiveFromAsync(buffer, address, cancellationToken).ConfigureAwait(false);
        SteamEndPoint.TryRead(address, out var steamId);

        return new()
        {
            ReceivedBytes = size,
            RemoteEndPoint = new SteamEndPoint(steamId),
        };
    }

    /// <summary>
    ///     Sends a message to the Steam user serialized in <paramref name="socketAddress" />.
    /// </summary>
    public ValueTask<int> SendToAsync(
        ReadOnlyMemory<byte> buffer, SocketAddress socketAddress, CancellationToken cancellationToken)
    {
        if (!SteamEndPoint.TryRead(socketAddress, out var steamId))
            return ValueTask.FromException<int>(
                new ArgumentException("Invalid Steam socket address", nameof(socketAddress)));

        return SendTo(buffer, steamId);
    }

    /// <summary>
    ///     Sends a message to a <see cref="SteamEndPoint" />.
    /// </summary>
    public ValueTask<int> SendToAsync(
        ReadOnlyMemory<byte> buffer, EndPoint remoteEndPoint, CancellationToken cancellationToken)
    {
        if (remoteEndPoint is not SteamEndPoint steamEndPoint)
            throw new ArgumentException($"endpoint must be a {nameof(SteamEndPoint)}", nameof(remoteEndPoint));

        return SendTo(buffer, steamEndPoint.SteamId);
    }

    /// <summary>
    ///     Wakes up a pending receive so it polls Steam right away.
    ///     Called by the session at the beginning of every frame.
    /// </summary>
    public void Update()
    {
        if (closed || receiveSignal.CurrentCount > 0)
            return;

        try
        {
            receiveSignal.Release();
        }
        catch (SemaphoreFullException)
        {
            // already signaled by a concurrent call
        }
    }

    /// <inheritdoc />
    public void Dispose() => Close();

    /// <inheritdoc />
    public void Close() => closed = true;

    static bool IsTransientSendError(SteamResult result) => result is
        SteamResult.NoConnection or
        SteamResult.ConnectFailed or
        SteamResult.LimitExceeded or
        SteamResult.RateLimitExceeded or
        SteamResult.Timeout or
        SteamResult.Busy or
        SteamResult.Ignored;

    ValueTask<int> SendTo(ReadOnlyMemory<byte> buffer, ulong steamId)
    {
        if (closed)
            return ValueTask.FromException<int>(new ObjectDisposedException(nameof(SteamSocket)));

        var result = steam.SendMessageToUser(steamId, buffer.Span, SendFlags, Port);

        if (result is SteamResult.OK)
            return ValueTask.FromResult(buffer.Length);

        // Like a lost UDP datagram: the protocol already retries and detects disconnections.
        if (IsTransientSendError(result))
        {
            Interlocked.Increment(ref droppedSentMessages);
            return ValueTask.FromResult(buffer.Length);
        }

        return ValueTask.FromException<int>(new SteamworksException(result));
    }

    unsafe bool TryReceive(Span<byte> buffer, SocketAddress address, out int payloadSize)
    {
        Span<nint> messages = stackalloc nint[1];

        while (true)
        {
            messages[0] = 0;
            if (steam.ReceiveMessagesOnChannel(Port, messages) <= 0 || messages[0] is 0)
            {
                payloadSize = 0;
                return false;
            }

            try
            {
                ref readonly var message = ref Unsafe.AsRef<SteamNetworkingMessage>(messages[0].ToPointer());

                // Never let an oversized (buggy or malicious) message, or a non Steam user,
                // break the receive loop: drop it.
                if (message.Size < 0 || message.Size > buffer.Length
                                     || !message.IdentityPeer.TryGetSteamId(out var steamId))
                {
                    Interlocked.Increment(ref droppedReceivedMessages);
                    continue;
                }

                new ReadOnlySpan<byte>(message.Data.ToPointer(), message.Size).CopyTo(buffer);
                SteamEndPoint.Write(address, steamId);
                payloadSize = message.Size;
                return true;
            }
            finally
            {
                steam.ReleaseMessage(messages[0]);
            }
        }
    }
}
