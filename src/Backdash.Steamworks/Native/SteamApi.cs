using System.Reflection;
using System.Runtime.InteropServices;

namespace Backdash.Steamworks.Native;

/// <summary>
///     The few <c>steam_api</c> flat API functions used, bound by hand.
/// </summary>
/// <remarks>
///     Nothing here initializes Steam: the game does it with the Steamworks wrapper of its choice.
///     The native library is loaded once per process, so these calls reach the same Steam instance
///     the wrapper initialized.
/// </remarks>
sealed unsafe class SteamApi
{
    const string MessagesAccessor = "SteamAPI_SteamNetworkingMessages_SteamAPI_v002";
    const string UtilsAccessor = "SteamAPI_SteamNetworkingUtils_SteamAPI_v004";

    /// <summary><c>k_ESteamNetworkingConfig_Callback_MessagesSessionRequest</c></summary>
    public const int ConfigCallbackMessagesSessionRequest = 204;

    /// <summary><c>k_ESteamNetworkingConfig_Global</c></summary>
    public const int ConfigScopeGlobal = 1;

    /// <summary><c>k_ESteamNetworkingGetConfigValue_OK</c></summary>
    public const int GetConfigValueOk = 1;

    /// <summary><c>k_ESteamNetworkingGetConfigValue_OKInherited</c></summary>
    public const int GetConfigValueOkInherited = 2;

    static readonly Lock loadLock = new();
    static SteamApi? instance;
    static string? loadError;

    public readonly delegate* unmanaged[Cdecl]<nint> SteamNetworkingMessages;
    public readonly delegate* unmanaged[Cdecl]<nint> SteamNetworkingUtils;

    public readonly delegate* unmanaged[Cdecl]<nint, SteamNetworkingIdentity*, void*, uint, int, int, int>
        SendMessageToUser;

    public readonly delegate* unmanaged[Cdecl]<nint, int, SteamNetworkingMessage**, int, int>
        ReceiveMessagesOnChannel;

    public readonly delegate* unmanaged[Cdecl]<nint, SteamNetworkingIdentity*, byte> AcceptSessionWithUser;
    public readonly delegate* unmanaged[Cdecl]<nint, SteamNetworkingIdentity*, int, byte> CloseChannelWithUser;
    public readonly delegate* unmanaged[Cdecl]<SteamNetworkingMessage*, void> ReleaseMessage;
    public readonly delegate* unmanaged[Cdecl]<nint, nint, byte> SetGlobalCallbackMessagesSessionRequest;
    public readonly delegate* unmanaged[Cdecl]<nint, int, int, nint, int*, void*, nuint*, int> GetConfigValue;

    SteamApi(nint library)
    {
        SteamNetworkingMessages = (delegate* unmanaged[Cdecl]<nint>)Export(library, MessagesAccessor);
        SteamNetworkingUtils = (delegate* unmanaged[Cdecl]<nint>)Export(library, UtilsAccessor);

        SendMessageToUser =
            (delegate* unmanaged[Cdecl]<nint, SteamNetworkingIdentity*, void*, uint, int, int, int>)
            Export(library, "SteamAPI_ISteamNetworkingMessages_SendMessageToUser");

        ReceiveMessagesOnChannel =
            (delegate* unmanaged[Cdecl]<nint, int, SteamNetworkingMessage**, int, int>)
            Export(library, "SteamAPI_ISteamNetworkingMessages_ReceiveMessagesOnChannel");

        AcceptSessionWithUser =
            (delegate* unmanaged[Cdecl]<nint, SteamNetworkingIdentity*, byte>)
            Export(library, "SteamAPI_ISteamNetworkingMessages_AcceptSessionWithUser");

        CloseChannelWithUser =
            (delegate* unmanaged[Cdecl]<nint, SteamNetworkingIdentity*, int, byte>)
            Export(library, "SteamAPI_ISteamNetworkingMessages_CloseChannelWithUser");

        ReleaseMessage =
            (delegate* unmanaged[Cdecl]<SteamNetworkingMessage*, void>)
            Export(library, "SteamAPI_SteamNetworkingMessage_t_Release");

        SetGlobalCallbackMessagesSessionRequest =
            (delegate* unmanaged[Cdecl]<nint, nint, byte>)
            Export(library, "SteamAPI_ISteamNetworkingUtils_SetGlobalCallback_MessagesSessionRequest");

        GetConfigValue =
            (delegate* unmanaged[Cdecl]<nint, int, int, nint, int*, void*, nuint*, int>)
            Export(library, "SteamAPI_ISteamNetworkingUtils_GetConfigValue");
    }

    /// <summary>
    ///     Native library name: <c>steam_api64.dll</c> on Windows, <c>libsteam_api.so</c> / <c>libsteam_api.dylib</c>
    ///     on Linux and macOS.
    /// </summary>
    static string LibraryName => OperatingSystem.IsWindows() ? "steam_api64" : "steam_api";

    /// <summary>
    ///     Gets the Steam API, or <see langword="null" /> when the native library could not be loaded.
    /// </summary>
    public static SteamApi? TryGet()
    {
        lock (loadLock)
        {
            if (instance is not null || loadError is not null)
                return instance;

            try
            {
                instance = Load();
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException
                                          or PlatformNotSupportedException)
            {
                loadError = e.Message;
            }

            return instance;
        }
    }

    /// <summary>
    ///     Gets the Steam API, throwing when the native library could not be loaded.
    /// </summary>
    public static SteamApi Get() =>
        TryGet() ?? throw new DllNotFoundException(
            $"Unable to load the Steam API native library ({LibraryName}): {loadError}. " +
            "Make sure the Steamworks SDK redistributable is next to the executable.");

    static SteamApi Load()
    {
        if (!Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("Backdash.Steamworks supports only 64-bit processes.");

        if (!NativeLibrary.TryLoad(LibraryName, Assembly.GetExecutingAssembly(), null, out var library))
            throw new DllNotFoundException($"{LibraryName} was not found");

        return new(library);
    }

    static nint Export(nint library, string name) =>
        NativeLibrary.TryGetExport(library, name, out var address)
            ? address
            : throw new EntryPointNotFoundException(
                $"{name} was not found in {LibraryName}. Update the Steamworks SDK redistributable.");
}
