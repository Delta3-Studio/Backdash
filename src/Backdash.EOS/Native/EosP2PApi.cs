using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Backdash.EOS.Native;

/// <summary>
///     The EOS P2P calls used by <see cref="EosP2PTransport" />, on its socket name and channel.
///     The peers are addressed by their <see cref="EosEndPoint" /> socket address.
/// </summary>
interface IEosP2PApi : IDisposable
{
    EosResult SendPacket(SocketAddress to, ReadOnlySpan<byte> data);

    /// <summary>
    ///     Receives the next packet of the channel. Returns <see cref="EosResult.NotFound" /> when there is none.
    ///     <paramref name="from" /> is <see langword="null" /> for a packet of another socket (dropped).
    /// </summary>
    EosResult ReceivePacket(Span<byte> buffer, out SocketAddress? from, out int size);

    EosResult AcceptConnection(SocketAddress remote);

    EosResult CloseConnections();

    /// <summary>
    ///     Sets the handler of the incoming connection requests on the socket, or removes it when
    ///     <see langword="null" />. The handler is called while the game ticks the EOS platform.
    /// </summary>
    void SetConnectionRequestHandler(Action<SocketAddress>? handler);
}

/// <summary>
///     <see cref="IEosP2PApi" /> calling the EOS SDK. Must be used from the thread that ticks the EOS platform.
/// </summary>
sealed unsafe class EosP2PApi : IEosP2PApi
{
    readonly EosApi api;
    readonly nint p2p;
    readonly nint localUser;
    readonly byte channel;
    readonly bool allowDelayedDelivery;
    readonly EosSocketId* socketId;

    // ProductUserId handles are owned by the SDK and valid while it runs: cache both ways
    readonly Dictionary<SocketAddress, nint> handles = [];
    readonly Dictionary<nint, SocketAddress> addresses = [];

    Action<SocketAddress>? connectionRequestHandler;
    GCHandle self;
    ulong notificationId;
    bool disposed;

    EosP2PApi(EosApi api, nint p2p, nint localUser, string socketName, byte channel, bool allowDelayedDelivery)
    {
        this.api = api;
        this.p2p = p2p;
        this.localUser = localUser;
        this.channel = channel;
        this.allowDelayedDelivery = allowDelayedDelivery;

        socketId = (EosSocketId*)NativeMemory.AllocZeroed((nuint)sizeof(EosSocketId));
        *socketId = EosSocketId.Create(socketName);
    }

    public static EosP2PApi Create(
        nint platform, string localProductUserId, string socketName, byte channel, bool allowDelayedDelivery)
    {
        if (platform is 0)
            throw new ArgumentException("The EOS platform handle is null", nameof(platform));

        var api = EosApi.Get();
        var p2p = api.GetP2PInterface(platform);
        if (p2p is 0)
            throw new InvalidOperationException("The EOS P2P interface is not available.");

        var localUser = FromString(api, new EosEndPoint(localProductUserId).ProductUserId);
        if (localUser is 0)
            throw new ArgumentException($"Invalid Product User ID: {localProductUserId}", nameof(localProductUserId));

        return new(api, p2p, localUser, socketName, channel, allowDelayedDelivery);
    }

    public EosResult SendPacket(SocketAddress to, ReadOnlySpan<byte> data)
    {
        var remoteUser = HandleOf(to);
        if (remoteUser is 0)
            return EosResult.InvalidUser;

        fixed (byte* dataPtr = data)
        {
            EosSendPacketOptions options = new()
            {
                ApiVersion = EosSendPacketOptions.ApiLatest,
                LocalUserId = localUser,
                RemoteUserId = remoteUser,
                SocketId = socketId,
                Channel = channel,
                DataLengthBytes = (uint)data.Length,
                Data = dataPtr,
                AllowDelayedDelivery = allowDelayedDelivery ? 1 : 0,
                Reliability = (int)EosPacketReliability.UnreliableUnordered,
                DisableAutoAcceptConnection = 0,
            };

            return (EosResult)api.SendPacket(p2p, &options);
        }
    }

    public EosResult ReceivePacket(Span<byte> buffer, out SocketAddress? from, out int size)
    {
        from = null;
        size = 0;
        var requestedChannel = channel;

        EosGetNextReceivedPacketSizeOptions sizeOptions = new()
        {
            ApiVersion = EosGetNextReceivedPacketSizeOptions.ApiLatest,
            LocalUserId = localUser,
            RequestedChannel = &requestedChannel,
        };

        uint nextSize;
        var result = (EosResult)api.GetNextReceivedPacketSize(p2p, &sizeOptions, &nextSize);
        if (result is not EosResult.Success)
            return result;

        if (nextSize > buffer.Length)
            return EosResult.LimitExceeded;

        EosReceivePacketOptions options = new()
        {
            ApiVersion = EosReceivePacketOptions.ApiLatest,
            LocalUserId = localUser,
            MaxDataSizeBytes = (uint)buffer.Length,
            RequestedChannel = &requestedChannel,
        };

        nint peer;
        EosSocketId packetSocket;
        byte packetChannel;
        uint written;

        fixed (byte* data = buffer)
            result = (EosResult)api.ReceivePacket(p2p, &options, &peer, &packetSocket, &packetChannel, data, &written);

        if (result is not EosResult.Success)
            return result;

        size = (int)written;
        if (packetSocket.NameEquals(in *socketId))
            from = AddressOf(peer);

        return EosResult.Success;
    }

    public EosResult AcceptConnection(SocketAddress remote)
    {
        var remoteUser = HandleOf(remote);
        if (remoteUser is 0)
            return EosResult.InvalidUser;

        EosAcceptConnectionOptions options = new()
        {
            ApiVersion = EosAcceptConnectionOptions.ApiLatest,
            LocalUserId = localUser,
            RemoteUserId = remoteUser,
            SocketId = socketId,
        };

        return (EosResult)api.AcceptConnection(p2p, &options);
    }

    public EosResult CloseConnections()
    {
        EosCloseConnectionsOptions options = new()
        {
            ApiVersion = EosCloseConnectionsOptions.ApiLatest,
            LocalUserId = localUser,
            SocketId = socketId,
        };

        return (EosResult)api.CloseConnections(p2p, &options);
    }

    public void SetConnectionRequestHandler(Action<SocketAddress>? handler)
    {
        connectionRequestHandler = handler;

        if (handler is null)
        {
            RemoveNotification();
            return;
        }

        if (notificationId is not 0)
            return;

        if (!self.IsAllocated)
            self = GCHandle.Alloc(this);

        EosAddNotifyPeerConnectionRequestOptions options = new()
        {
            ApiVersion = EosAddNotifyPeerConnectionRequestOptions.ApiLatest,
            LocalUserId = localUser,
            SocketId = socketId,
        };

        delegate* unmanaged[Cdecl]<EosIncomingConnectionRequestInfo*, void> callback = &OnIncomingConnectionRequest;
        notificationId = api.AddNotifyPeerConnectionRequest(p2p, &options, GCHandle.ToIntPtr(self), (nint)callback);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;

        RemoveNotification();
        if (self.IsAllocated)
            self.Free();

        NativeMemory.Free(socketId);
    }

    void RemoveNotification()
    {
        if (notificationId is 0)
            return;

        api.RemoveNotifyPeerConnectionRequest(p2p, notificationId);
        notificationId = 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void OnIncomingConnectionRequest(EosIncomingConnectionRequestInfo* info)
    {
        // Exceptions must never cross the native boundary.
        try
        {
            if (GCHandle.FromIntPtr(info->ClientData).Target is EosP2PApi { connectionRequestHandler: { } handler } p2pApi)
                handler(p2pApi.AddressOf(info->RemoteUserId));
        }
        catch
        {
            // ignored: an unknown request is simply not accepted
        }
    }

    nint HandleOf(SocketAddress address)
    {
        if (handles.TryGetValue(address, out var handle))
            return handle;

        var ascii = EosEndPoint.ReadAscii(address);
        if (ascii.IsEmpty)
            return 0;

        Span<char> chars = stackalloc char[ascii.Length];
        for (var i = 0; i < ascii.Length; i++)
            chars[i] = (char)ascii[i];

        handle = FromString(api, chars);
        if (handle is 0)
            return 0;

        // the address may be a reused buffer: keep a copy
        SocketAddress key = new(address.Family, address.Size);
        address.Buffer.Span[..address.Size].CopyTo(key.Buffer.Span);
        handles[key] = handle;
        addresses.TryAdd(handle, key);
        return handle;
    }

    SocketAddress AddressOf(nint handle)
    {
        if (addresses.TryGetValue(handle, out var address))
            return address;

        const int bufferSize = EosEndPoint.MaxProductUserIdLength + 1;
        var buffer = stackalloc byte[bufferSize];
        var length = bufferSize;

        if ((EosResult)api.ProductUserIdToString(handle, buffer, &length) is not EosResult.Success)
            throw new EosException(EosResult.InvalidUser, "Unable to read the Product User ID of a peer");

        var productUserId = System.Text.Encoding.ASCII.GetString(buffer, Math.Max(length - 1, 0));
        address = new EosEndPoint(productUserId).Serialize();
        addresses[handle] = address;
        handles.TryAdd(address, handle);
        return address;
    }

    static nint FromString(EosApi api, ReadOnlySpan<char> productUserId)
    {
        var ascii = stackalloc byte[productUserId.Length + 1];
        for (var i = 0; i < productUserId.Length; i++)
            ascii[i] = (byte)productUserId[i];

        ascii[productUserId.Length] = 0;
        return api.ProductUserIdFromString(ascii);
    }
}
