using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Backdash.EOS.Native;

// Layouts from the EOS SDK headers (eos_p2p_types.h). Natural alignment, the same on every 64-bit platform.

/// <summary><c>EOS_P2P_SocketId</c></summary>
[StructLayout(LayoutKind.Sequential)]
struct EosSocketId
{
    public const int ApiLatest = 1;
    public const int MaxNameLength = 32;

    public int ApiVersion;
    public SocketNameBuffer SocketName;

    [InlineArray(MaxNameLength + 1)]
    public struct SocketNameBuffer
    {
        byte element;
    }

    public static EosSocketId Create(string name)
    {
        EosSocketId socketId = new() { ApiVersion = ApiLatest };
        System.Text.Encoding.ASCII.GetBytes(name, socketId.SocketName);
        return socketId;
    }

    public readonly bool NameEquals(in EosSocketId other) =>
        ((ReadOnlySpan<byte>)SocketName).SequenceEqual(other.SocketName);
}

/// <summary><c>EOS_P2P_SendPacketOptions</c></summary>
[StructLayout(LayoutKind.Sequential)]
unsafe struct EosSendPacketOptions
{
    public const int ApiLatest = 3;

    public int ApiVersion;
    public nint LocalUserId;
    public nint RemoteUserId;
    public EosSocketId* SocketId;
    public byte Channel;
    public uint DataLengthBytes;
    public void* Data;
    public int AllowDelayedDelivery;
    public int Reliability;
    public int DisableAutoAcceptConnection;
}

/// <summary><c>EOS_P2P_GetNextReceivedPacketSizeOptions</c></summary>
[StructLayout(LayoutKind.Sequential)]
unsafe struct EosGetNextReceivedPacketSizeOptions
{
    public const int ApiLatest = 2;

    public int ApiVersion;
    public nint LocalUserId;
    public byte* RequestedChannel;
}

/// <summary><c>EOS_P2P_ReceivePacketOptions</c></summary>
[StructLayout(LayoutKind.Sequential)]
unsafe struct EosReceivePacketOptions
{
    public const int ApiLatest = 2;

    public int ApiVersion;
    public nint LocalUserId;
    public uint MaxDataSizeBytes;
    public byte* RequestedChannel;
}

/// <summary><c>EOS_P2P_AcceptConnectionOptions</c></summary>
[StructLayout(LayoutKind.Sequential)]
unsafe struct EosAcceptConnectionOptions
{
    public const int ApiLatest = 1;

    public int ApiVersion;
    public nint LocalUserId;
    public nint RemoteUserId;
    public EosSocketId* SocketId;
}

/// <summary><c>EOS_P2P_CloseConnectionsOptions</c></summary>
[StructLayout(LayoutKind.Sequential)]
unsafe struct EosCloseConnectionsOptions
{
    public const int ApiLatest = 1;

    public int ApiVersion;
    public nint LocalUserId;
    public EosSocketId* SocketId;
}

/// <summary><c>EOS_P2P_AddNotifyPeerConnectionRequestOptions</c></summary>
[StructLayout(LayoutKind.Sequential)]
unsafe struct EosAddNotifyPeerConnectionRequestOptions
{
    public const int ApiLatest = 1;

    public int ApiVersion;
    public nint LocalUserId;
    public EosSocketId* SocketId;
}

/// <summary><c>EOS_P2P_OnIncomingConnectionRequestInfo</c></summary>
[StructLayout(LayoutKind.Sequential)]
unsafe struct EosIncomingConnectionRequestInfo
{
    public nint ClientData;
    public nint LocalUserId;
    public nint RemoteUserId;
    public EosSocketId* SocketId;
}

/// <summary><c>EOS_EPacketReliability</c></summary>
enum EosPacketReliability
{
    UnreliableUnordered = 0,
}
