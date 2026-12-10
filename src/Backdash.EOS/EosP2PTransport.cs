using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Backdash.EOS.Native;
using Backdash.Network.Client;
using Backdash.Options;

namespace Backdash.EOS;

/// <summary>
///     Backdash transport over the <a href="https://dev.epicgames.com/docs/game-services/p-2-p">EOS P2P interface</a>:
///     the socket factory and the plugin of one session.
/// </summary>
/// <remarks>
///     <para>
///         The EOS SDK must be called from the thread that ticks the EOS platform (<c>EOS_Platform_Tick</c>).
///         So the session does not call EOS from its network threads: the packets are exchanged with EOS
///         when the game calls <see cref="INetcodeSession.BeginFrame" /> and <see cref="INetcodeSession.AdvanceFrame" />,
///         which must run on the thread that ticks the EOS platform.
///     </para>
///     <para>
///         The session port (<c>WithPort</c>) is used as the EOS P2P channel: set it explicitly to the same value,
///         from 0 to 255, on every peer. Use <see cref="EosEndPoint" /> for the remote players and spectators.
///     </para>
///     <para>
///         Use one instance per session. Usually configured by
///         <see cref="EosBuilderExtensions.UseEpicOnlineServices{TInput}(NetcodeSessionBuilder{TInput}, EosP2PTransport)" />.
///     </para>
/// </remarks>
public sealed class EosP2PTransport : IPeerSocketFactory, INetcodePlugin
{
    /// <summary>
    ///     Maximum size of an EOS P2P packet (<c>EOS_P2P_MAX_PACKET_SIZE</c>).
    /// </summary>
    public const int MaxPacketSize = 1170;

    readonly Func<int, IEosP2PApi> createApi;
    readonly Lock endpointsLock = new();
    readonly Dictionary<SocketAddress, int> endpoints = [];
    readonly byte[] receiveBuffer = new byte[MaxPacketSize];

    IEosP2PApi? api;
    MessagePeerSocket? socket;
    long droppedSentPackets;
    long droppedReceivedPackets;
    bool disposed;

    /// <summary>
    ///     Initializes a new instance of the <see cref="EosP2PTransport" /> class.
    /// </summary>
    /// <param name="platformHandle">
    ///     The EOS platform handle (<c>EOS_HPlatform</c>), e.g. <c>PlatformInterface.InnerHandle</c> with the
    ///     official C# SDK.
    /// </param>
    /// <param name="localProductUserId">The Product User ID of the local user, logged in with EOS Connect.</param>
    /// <param name="options">Transport options.</param>
    public EosP2PTransport(nint platformHandle, string localProductUserId, EosP2POptions? options = null)
        : this(options ?? new(), opts => channel => EosP2PApi.Create(
            platformHandle, localProductUserId, opts.SocketName, channel, opts.AllowDelayedDelivery))
    {
        if (platformHandle is 0)
            throw new ArgumentException("The EOS platform handle is null", nameof(platformHandle));

        if (!EosEndPoint.TryParse(localProductUserId, out _))
            throw new ArgumentException($"Invalid Product User ID: {localProductUserId}", nameof(localProductUserId));
    }

    internal EosP2PTransport(EosP2POptions options, Func<EosP2POptions, Func<byte, IEosP2PApi>> apiFactory)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        Options = options;

        var create = apiFactory(options);
        createApi = port => create(checked((byte)port));
    }

    /// <summary>
    ///     The transport options.
    /// </summary>
    public EosP2POptions Options { get; }

    /// <summary>
    ///     The EOS P2P channel, which is the session port. <see langword="null" /> before the socket is created.
    /// </summary>
    public byte? Channel { get; private set; }

    /// <summary>
    ///     Number of packets EOS did not send: no connection, or rate limited.
    /// </summary>
    public long DroppedSentPackets => Interlocked.Read(ref droppedSentPackets) + (socket?.DroppedSentMessages ?? 0);

    /// <summary>
    ///     Number of received packets dropped: from another socket, or the session receive queue was full.
    /// </summary>
    public long DroppedReceivedPackets =>
        Interlocked.Read(ref droppedReceivedPackets) + (socket?.DroppedReceivedMessages ?? 0);

    /// <inheritdoc />
    /// <exception cref="ArgumentOutOfRangeException">The port is not a valid EOS channel (0 to 255).</exception>
    /// <exception cref="InvalidOperationException">The transport already created its socket.</exception>
    public IPeerSocket Create(int port, NetcodeOptions options)
    {
        ObjectDisposedException.ThrowIf(disposed, this);

        if (port is < byte.MinValue or > byte.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(port), port,
                "The session port is the EOS P2P channel: set it from 0 to 255 (WithPort), the same on every peer.");

        if (socket is not null)
            throw new InvalidOperationException($"An {nameof(EosP2PTransport)} can only be used by one session.");

        api = createApi(port);
        Channel = (byte)port;

        socket = new(port, Send, new()
        {
            AddressFamily = AddressFamily.Unspecified,
            SendMode = MessageSendMode.Queued,
            ReceiveQueueCapacity = Options.QueueCapacity,
            SendQueueCapacity = Options.QueueCapacity,
            EndPointFactory = EosEndPoint.FromSocketAddress,
        });

        return socket;
    }

    /// <summary>
    ///     Sends the packets queued by the session and receives the packets from EOS.
    ///     Called on every <see cref="INetcodeSession.BeginFrame" />, <see cref="INetcodeSession.AdvanceFrame" />
    ///     and <see cref="INetcodeSession.Pump" />: prefer calling <see cref="INetcodeSession.Pump" /> (on the EOS
    ///     tick thread) to exchange packets between frames, e.g. while the game is paused.
    /// </summary>
    /// <returns>The number of packets received.</returns>
    public int Pump()
    {
        if (disposed || api is null || socket is null)
            return 0;

        socket.FlushSends();

        var received = 0;
        for (var i = 0; i < Options.MaxPacketsPerPump; i++)
        {
            if (api.ReceivePacket(receiveBuffer, out var from, out var size) is not EosResult.Success)
                break;

            if (from is not null && socket.TryPush(from, receiveBuffer.AsSpan(0, size)))
                received++;
            else if (from is null)
                Interlocked.Increment(ref droppedReceivedPackets);
        }

        return received;
    }

    /// <inheritdoc />
    public void OnSessionStart(INetcodeSession session)
    {
        if (api is null)
            throw new InvalidOperationException($"The session socket was not created by this {nameof(EosP2PTransport)}");

        if (Options.AutoAcceptConnections)
            api.SetConnectionRequestHandler(OnConnectionRequest);
    }

    /// <inheritdoc />
    public void OnSessionClose(INetcodeSession session) => api?.SetConnectionRequestHandler(null);

    /// <inheritdoc />
    public void OnEndpointAdded(INetcodeSession session, EndPoint endpoint, NetcodePlayer player)
    {
        var address = AsEosEndPoint(endpoint).Serialize();
        lock (endpointsLock)
            CollectionsMarshal.GetValueRefOrAddDefault(endpoints, address, out _)++;
    }

    /// <inheritdoc />
    public void OnEndpointClosed(INetcodeSession session, EndPoint endpoint, NetcodePlayer player)
    {
        var address = AsEosEndPoint(endpoint).Serialize();
        lock (endpointsLock)
            if (endpoints.TryGetValue(address, out var count))
            {
                if (count > 1)
                    endpoints[address] = count - 1;
                else
                    endpoints.Remove(address);
            }
    }

    /// <inheritdoc />
    public void OnFrameBegin(INetcodeSession session, bool isSynchronizing) => Pump();

    /// <inheritdoc />
    public void OnFrameEnd(INetcodeSession session) => Pump();

    /// <inheritdoc />
    public void OnPump(INetcodeSession session) => Pump();

    /// <summary>
    ///     Closes the EOS connections of the socket. Call it on the EOS tick thread (disposing the session does).
    /// </summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;

        if (api is null)
            return;

        try
        {
            api.SetConnectionRequestHandler(null);
            api.CloseConnections();
        }
        finally
        {
            api.Dispose();
        }
    }

    /// <summary>
    ///     Whether a connection request from <paramref name="remote" /> is accepted: it is a session endpoint.
    /// </summary>
    internal bool IsEndpoint(SocketAddress remote)
    {
        lock (endpointsLock)
            return endpoints.ContainsKey(remote);
    }

    void OnConnectionRequest(SocketAddress remote)
    {
        if (!disposed && IsEndpoint(remote))
            api?.AcceptConnection(remote);
    }

    void Send(SocketAddress recipient, ReadOnlySpan<byte> payload)
    {
        if (disposed || api is null)
            return;

        var result = api.SendPacket(recipient, payload);
        switch (result)
        {
            case EosResult.Success:
                return;

            // like a lost datagram: the protocol already retries
            case EosResult.NoConnection
                or EosResult.LimitExceeded
                or EosResult.TooManyRequests
                or EosResult.InvalidUser:
                Interlocked.Increment(ref droppedSentPackets);
                return;

            default:
                throw new EosException(result, $"EOS_P2P_SendPacket failed: {result}");
        }
    }

    static EosEndPoint AsEosEndPoint(EndPoint endPoint) =>
        endPoint as EosEndPoint
        ?? throw new ArgumentException($"endpoint was not an {nameof(EosEndPoint)}: {endPoint}", nameof(endPoint));
}
