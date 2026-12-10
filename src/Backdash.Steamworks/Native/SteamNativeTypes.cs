using System.Runtime.InteropServices;

namespace Backdash.Steamworks.Native;

/// <summary>
///     <c>SteamNetworkingIdentity</c> from <c>steamnetworkingtypes.h</c> (packed, 136 bytes).
///     Only the SteamID representation is mapped.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 136)]
struct SteamNetworkingIdentity
{
    /// <summary><c>k_ESteamNetworkingIdentityType_SteamID</c></summary>
    public const int SteamIdType = 16;

    [FieldOffset(0)] public int Type;
    [FieldOffset(4)] public int Size;
    [FieldOffset(8)] public ulong SteamId64;

    public static SteamNetworkingIdentity FromSteamId(ulong steamId) => new()
    {
        Type = SteamIdType,
        Size = sizeof(ulong),
        SteamId64 = steamId,
    };

    public readonly bool TryGetSteamId(out ulong steamId)
    {
        if (Type is SteamIdType && Size is sizeof(ulong))
        {
            steamId = SteamId64;
            return true;
        }

        steamId = 0;
        return false;
    }
}

/// <summary>
///     <c>SteamNetworkingMessage_t</c> from <c>steamnetworkingtypes.h</c>.
///     Only the fields used are mapped. The offsets are the same on every 64-bit platform.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 216)]
struct SteamNetworkingMessage
{
    [FieldOffset(0)] public nint Data;
    [FieldOffset(8)] public int Size;
    [FieldOffset(16)] public SteamNetworkingIdentity IdentityPeer;
    [FieldOffset(192)] public int Channel;
}

/// <summary>
///     <c>ESteamNetworkingSendType</c> flags.
/// </summary>
[Flags]
enum SteamSendFlags
{
    UnreliableNoNagle = 1,
    AutoRestartBrokenSession = 32,
}
