using System.Reflection;
using System.Runtime.InteropServices;

namespace Backdash.EOS.Native;

/// <summary>
///     The few EOS SDK functions used, bound by hand.
/// </summary>
/// <remarks>
///     Nothing here initializes EOS: the game creates the platform with the EOS wrapper of its choice.
///     The native library is loaded once per process, so these calls reach the same SDK instance.
/// </remarks>
sealed unsafe class EosApi
{
    static readonly Lock loadLock = new();
    static EosApi? instance;
    static string? loadError;

    public readonly delegate* unmanaged[Cdecl]<nint, nint> GetP2PInterface;
    public readonly delegate* unmanaged[Cdecl]<nint, EosSendPacketOptions*, int> SendPacket;

    public readonly delegate* unmanaged[Cdecl]<nint, EosGetNextReceivedPacketSizeOptions*, uint*, int>
        GetNextReceivedPacketSize;

    public readonly delegate* unmanaged[Cdecl]<nint, EosReceivePacketOptions*, nint*, EosSocketId*, byte*, void*,
        uint*, int> ReceivePacket;

    public readonly delegate* unmanaged[Cdecl]<nint, EosAcceptConnectionOptions*, int> AcceptConnection;
    public readonly delegate* unmanaged[Cdecl]<nint, EosCloseConnectionsOptions*, int> CloseConnections;

    public readonly delegate* unmanaged[Cdecl]<nint, EosAddNotifyPeerConnectionRequestOptions*, nint, nint, ulong>
        AddNotifyPeerConnectionRequest;

    public readonly delegate* unmanaged[Cdecl]<nint, ulong, void> RemoveNotifyPeerConnectionRequest;
    public readonly delegate* unmanaged[Cdecl]<byte*, nint> ProductUserIdFromString;
    public readonly delegate* unmanaged[Cdecl]<nint, byte*, int*, int> ProductUserIdToString;

    EosApi(nint library)
    {
        GetP2PInterface = (delegate* unmanaged[Cdecl]<nint, nint>)Export(library, "EOS_Platform_GetP2PInterface");
        SendPacket = (delegate* unmanaged[Cdecl]<nint, EosSendPacketOptions*, int>)
            Export(library, "EOS_P2P_SendPacket");
        GetNextReceivedPacketSize = (delegate* unmanaged[Cdecl]<nint, EosGetNextReceivedPacketSizeOptions*, uint*, int>)
            Export(library, "EOS_P2P_GetNextReceivedPacketSize");
        ReceivePacket = (delegate* unmanaged[Cdecl]<nint, EosReceivePacketOptions*, nint*, EosSocketId*, byte*, void*,
            uint*, int>)Export(library, "EOS_P2P_ReceivePacket");
        AcceptConnection = (delegate* unmanaged[Cdecl]<nint, EosAcceptConnectionOptions*, int>)
            Export(library, "EOS_P2P_AcceptConnection");
        CloseConnections = (delegate* unmanaged[Cdecl]<nint, EosCloseConnectionsOptions*, int>)
            Export(library, "EOS_P2P_CloseConnections");
        AddNotifyPeerConnectionRequest =
            (delegate* unmanaged[Cdecl]<nint, EosAddNotifyPeerConnectionRequestOptions*, nint, nint, ulong>)
            Export(library, "EOS_P2P_AddNotifyPeerConnectionRequest");
        RemoveNotifyPeerConnectionRequest = (delegate* unmanaged[Cdecl]<nint, ulong, void>)
            Export(library, "EOS_P2P_RemoveNotifyPeerConnectionRequest");
        ProductUserIdFromString = (delegate* unmanaged[Cdecl]<byte*, nint>)
            Export(library, "EOS_ProductUserId_FromString");
        ProductUserIdToString = (delegate* unmanaged[Cdecl]<nint, byte*, int*, int>)
            Export(library, "EOS_ProductUserId_ToString");
    }

    /// <summary>
    ///     Native library name: <c>EOSSDK-Win64-Shipping.dll</c>, <c>libEOSSDK-Linux-Shipping.so</c> or
    ///     <c>libEOSSDK-Mac-Shipping.dylib</c>.
    /// </summary>
    static string LibraryName
    {
        get
        {
            if (OperatingSystem.IsWindows()) return "EOSSDK-Win64-Shipping";
            if (OperatingSystem.IsMacOS()) return "EOSSDK-Mac-Shipping";
            return "EOSSDK-Linux-Shipping";
        }
    }

    /// <summary>
    ///     Gets the EOS API, throwing when the native library could not be loaded.
    /// </summary>
    public static EosApi Get()
    {
        lock (loadLock)
        {
            if (instance is not null)
                return instance;

            if (loadError is null)
                try
                {
                    instance = Load();
                    return instance;
                }
                catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException
                                              or PlatformNotSupportedException)
                {
                    loadError = e.Message;
                }

            throw new DllNotFoundException(
                $"Unable to load the EOS SDK native library ({LibraryName}): {loadError}. " +
                "Make sure the EOS SDK library is next to the executable.");
        }
    }

    static EosApi Load()
    {
        if (!Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("Backdash.EOS supports only 64-bit processes.");

        if (!NativeLibrary.TryLoad(LibraryName, Assembly.GetExecutingAssembly(), null, out var library))
            throw new DllNotFoundException($"{LibraryName} was not found");

        return new(library);
    }

    static nint Export(nint library, string name) =>
        NativeLibrary.TryGetExport(library, name, out var address)
            ? address
            : throw new EntryPointNotFoundException(
                $"{name} was not found in {LibraryName}. Update the EOS SDK library.");
}
